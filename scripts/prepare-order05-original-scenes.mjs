import fs from 'node:fs';
import path from 'node:path';
import crypto from 'node:crypto';
import assert from 'node:assert/strict';
import {fileURLToPath} from 'node:url';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const output = 'ios-client/Assets/Recovery/OriginalSceneContent';
const sourceRoot = process.env.KAIRISEI_PC_EXPORT_ROOT ?? root;
const capacityOnly = process.argv.includes('--capacity-only');
const archiveSearchOnly = process.argv.includes('--archive-search-only');
const archiveMaterialOnly = process.argv.includes('--archive-material-only');
const cardDetailOnly = process.argv.includes('--card-detail-only');
const capacityRoot = 'test-output/pc-ui-callback-pass2-export-lyd/ExportedProject/Assets';
const purchaseRoot = 'test-output/pc-capacity-purchase-export-lyd/ExportedProject/Assets';
const archiveSearchRoot = 'test-output/pc-archive-search-export-lyd/ExportedProject/Assets';
const archiveMaterialRoot = 'test-output/order06-09-resource-cohort/export-expanded/ExportedProject/Assets';
const cardDetailRoot = 'test-output/order06-09-resource-cohort/export-with-cardinfo/ExportedProject/Assets';
const roots = ['recovered-unity/ExportedProject/Assets', 'test-output/order05-scene-export/ExportedProject/Assets', 'test-output/order05-home-pc-export/ExportedProject/Assets'];
const guidIndex = new Map(), guidCandidates = new Map(), files = [], origins = new Map();
const sha = bytes => crypto.createHash('sha256').update(bytes).digest('hex');
const text = relative => fs.readFileSync(path.join(sourceRoot, relative), 'utf8');
function visit(relative) {
  for (const child of fs.readdirSync(path.join(sourceRoot, relative), {withFileTypes: true})) {
    const file = relative + '/' + child.name;
    if (child.isDirectory()) visit(file);
    else if (child.name.endsWith('.meta')) {
      const guid = text(file).match(/^guid:\s*([a-f0-9]{32})\s*$/m)?.[1];
      if (guid) { guidIndex.set(guid, file.slice(0, -5)); if(!guidCandidates.has(guid))guidCandidates.set(guid,[]);guidCandidates.get(guid).push(file.slice(0,-5)); }
    } else files.push(file);
  }
}
const exportRoots = archiveSearchOnly ? [roots[0], archiveSearchRoot] :
  archiveMaterialOnly ? [roots[0], archiveMaterialRoot] :
  cardDetailOnly ? [roots[0], cardDetailRoot] :
  capacityOnly ? [roots[0], capacityRoot, purchaseRoot] : [...roots, capacityRoot, purchaseRoot, archiveSearchRoot];
exportRoots.forEach(visit);
fs.mkdirSync(path.join(root, output), {recursive: true});
function record(relative) {
  const data = fs.readFileSync(path.join(sourceRoot, relative));
  origins.set(relative, {file: relative, bytes: data.length, sha256: sha(data)});
}
function scalar(block, key, fallback = '') {
  const raw = block.match(new RegExp('^  ' + key + ':([^\\r\\n]*)', 'm'))?.[1].trim();
  if (!raw) return fallback;
  if (raw.startsWith('"')) return JSON.parse(raw);
  if (raw.startsWith("'")) return raw.slice(1, -1).replaceAll("''", "'");
  return raw;
}
function ref(block, key) {
  const raw = scalar(block, key);
  return {id: raw.match(/fileID:\s*(-?\d+)/)?.[1] ?? '0', guid: raw.match(/guid:\s*([a-f0-9]{32})/)?.[1] ?? null};
}
function vector(block, key, keys, fallback) {
  const raw = scalar(block, key);
  return keys.map((k, i) => {
    const match = raw.match(new RegExp('(?:\\{|,\\s*)' + k + ':\\s*([^,}]+)'));
    const value = match ? Number(match[1]) : fallback[i];
    assert(Number.isFinite(value), `${key}.${k} is not finite`);
    return value;
  });
}
function blocks(relative) {
  record(relative);
  return text(relative).split(/^--- !u!/m).slice(1).map(block => {
    const match = block.match(/^(\d+) &(-?\d+)\r?\n([^:\r\n]+):/);
    assert(match, `Invalid Unity block: ${relative}`);
    return {type: Number(match[1]), id: match[2], name: match[3], text: block};
  });
}
const atlasCache = new Map(), textures = new Map(), missing = [];
function animationPose(file) {
  record(file);const value=text(file);const result={position:[],scale:[],alpha:[]};
  for(const [kind,key] of [['m_PositionCurves','position'],['m_ScaleCurves','scale']]){
    const section=value.match(new RegExp('^  '+kind+':\\r?\\n([\\s\\S]*?)(?=^  m_|(?![\\s\\S]))','m'))?.[1];
    if(!section)continue;
    for(const match of section.matchAll(/^  - curve:\r?\n([\s\S]*?)(?=^  - curve:|(?![\s\S]))/gm)){
      const curve=match[1],pathValue=curve.match(/^    path:([^\r\n]*)/m)?.[1].trim()??'';
      const keys=[...curve.matchAll(/^        time:\s*([^\r\n]+)\r?\n        value:\s*\{x:\s*([^,]+), y:\s*([^,]+), z:\s*([^}]+)\}/gm)].map(m=>({time:Number(m[1]),value:[Number(m[2]),Number(m[3]),Number(m[4])]}));
      if(keys.length)result[key].push({path:pathValue,keys});
    }
  }
  const floats=value.match(/^  m_FloatCurves:\r?\n([\s\S]*?)(?=^  m_|(?![\s\S]))/m)?.[1];
  if(floats)for(const m of floats.matchAll(/^  - serializedVersion:[^\r\n]*\r?\n([\s\S]*?)(?=^  - serializedVersion:|(?![\s\S]))/gm)){
    if(!/^    attribute: color.a\s*$/m.test(m[1]))continue;
    const keys=[...m[1].matchAll(/^        time:\s*([^\r\n]+)\r?\n        value:\s*([^\r\n]+)/gm)].map(v=>({time:Number(v[1]),value:Number(v[2])}));
    if(keys.length)result.alpha.push({path:m[1].match(/^    path:([^\r\n]*)/m)?.[1].trim()??'',keys});
  }
  return result;
}
function copyTexture(relative) {
  record(relative);
  const bytes = fs.readFileSync(path.join(sourceRoot, relative));
  assert(bytes.subarray(0, 8).equals(Buffer.from([137,80,78,71,13,10,26,10])));
  const key = 'original-' + sha(Buffer.from(relative)).slice(0, 16);
  if (!textures.has(key)) {
    fs.writeFileSync(path.join(root, output, key + '.png'), bytes);
    textures.set(key, {key, file: key + '.png', source: relative, sha256: sha(bytes), width: bytes.readUInt32BE(16), height: bytes.readUInt32BE(20)});
  }
  return textures.get(key);
}
// Resolve the authored atlas first and recover the PC menu's unreferenced main-quest frame.
function atlasFor(widget, sceneName) {
  const direct = ref(widget, 'mAtlas');
  let source = direct.guid ? guidIndex.get(direct.guid) : null;
  // Cmn_Window04 binds its six sprites through the controller's Cmn5 settings.
  if (['CapacityLimit', 'CardCapacityPurchase', 'PastQuestSearch', 'PastQuestSearchPicker'].includes(sceneName))
    source = roots[0] + '/Resources/03_ui_assets/atlas/Cmn5.prefab';
  else if (sceneName === 'PastQuestMaterial')
    source = roots[0] + '/Resources/03_ui_assets/atlas/TeamSlSt96.prefab';
  if (sceneName === 'CardDetail') return readAtlas(cardInfoAtlas(widget, source));
  if (!source) {
    const lookup = scalar(widget, 'mAtlasPath').toLowerCase();
    const name = scalar(widget, 'mAtlasName').toLowerCase();
    source = [...files].reverse().find(p => p.toLowerCase().endsWith('/resources/' + lookup + '.prefab'))
      ?? [...files].reverse().find(p => name && p.toLowerCase().endsWith('/atlas/' + name + '.prefab'));
  }
  if (!source && sceneName === 'Menu' && scalar(widget, 'mSpriteName') === 'SideBtn_HomeMainQuest') {
    source = roots[1] + '/resources/03_ui_assets/menu/atlas/Menu5.prefab';
  }
  return readAtlas(source);
}

// Decode a known NGUI atlas once so scene sprites and runtime-selected frames share identical rectangles.
function readAtlas(source) {
  if (!source || !source.endsWith('.prefab')) return null;
  if (atlasCache.has(source)) return atlasCache.get(source);
  const data = blocks(source).find(b => b.type === 114 && /^  sprites:/m.test(b.text))?.text;
  if (!data) return null;
  const name = path.posix.basename(source, '.prefab');
  const image = path.posix.dirname(source) + '/material/' + name + '.png';
  if (!fs.existsSync(path.join(sourceRoot, image))) return null;
  const texture = copyTexture(image), sprites = {};
  for (const match of data.matchAll(/^  - name:([^\r\n]+)\r?\n([\s\S]*?)(?=^  - name:|^  mCoordinates:|(?![\s\S]))/gm)) {
    const name = match[1].trim(), body = match[2];
    const parseRect = kind => {
      const section = body.match(new RegExp('^    ' + kind + ':\\r?\\n([\\s\\S]*?)(?=^    [a-zA-Z]|(?![\\s\\S]))', 'm'))?.[1];
      if (!section) return null;
      return ['x','y','width','height'].map(key => Number(section.match(new RegExp('^      ' + key + ':\\s*([^\\r\\n]+)', 'm'))?.[1]));
    };
    const outer = parseRect('outer'), inner = parseRect('inner');
    assert(outer && outer.every(Number.isFinite), `Atlas rectangle missing ${source} ${name}`);
    assert(outer[0] >= 0 && outer[1] >= 0 && outer[2] > 0 && outer[3] > 0 && outer[0] + outer[2] <= texture.width && outer[1] + outer[3] <= texture.height, `Atlas frame outside texture ${source} ${name}`);
    sprites[name] = {texture: texture.key, uv: [outer[0]/texture.width, (texture.height-outer[1]-outer[3])/texture.height, outer[2]/texture.width, outer[3]/texture.height], outer, inner,
      rotated: /^    rotated:\s*1/m.test(body)};
  }
  const result = {source, texture, sprites};
  atlasCache.set(source, result);
  return result;
}
// Resolve the scene's local atlas references and the deferred atlas assigned by CardInfoWindow.
function cardInfoAtlas(widget, source) {
  const guid = ref(widget, 'mAtlas').guid;
  if (guid === '3be73cfc32534ea4db114b8892201fcb') return roots[0] + '/Resources/03_ui_assets/atlas/Num_110.prefab';
  if (guid === '64c742b00a286c34d8b060c8c108aa60') return roots[0] + '/Resources/03_ui_assets/atlas/Cmn5.prefab';
  const frame = scalar(widget, 'mSpriteName');
  if (source && readAtlas(source)?.sprites[frame]) return source;
  const group = cardDetailRoot + '/resources/03_ui_assets/cardinfo/atlas/';
  const preferred = scalar(widget, 'mAtlasName') || 'CardInfo';
  for (const atlas of new Set([preferred, 'CardInfo', 'CardInfo2', 'CardInfo3', 'CardInfo4', 'CardInfo99'])) {
    const file = group + atlas + '.prefab';
    if (readAtlas(file)?.sprites[frame]) return file;
  }
  return source;
}

function scene(name, source) {
  const data = blocks(source), gameObjects = new Map(data.filter(b => b.type === 1).map(b => [b.id, b]));
  const transforms = new Map(data.filter(b => b.type === 4).map(b => [b.id, b]));
  const scripts = data.filter(b => b.type === 114);
  const nodes = [];
  for (const [id, object] of gameObjects) {
    const transform = [...transforms.values()].find(b => ref(b.text, 'm_GameObject').id === id);
    if (!transform) continue;
    const components = scripts.filter(b => ref(b.text, 'm_GameObject').id === id);
    const parentTransform = transforms.get(ref(transform.text, 'm_Father').id);
    const widgets = [];
    for (const component of components) {
      const type = path.posix.basename(guidIndex.get(ref(component.text, 'm_Script').guid) ?? '', '.cs');
      if (type !== 'UISprite' && type !== 'UILabel' && type !== 'UITexture') continue;
      const widget = {id: component.id, kind: type, pivot: Number(scalar(component.text, 'mPivot', '4')), depth: Number(scalar(component.text, 'mDepth', '0')),
        color: vector(component.text, 'mColor', ['r','g','b','a'], [1,1,1,1]), enabled: scalar(component.text, 'm_Enabled', '1') === '1'};
      if (type === 'UISprite') {
        const atlas = atlasFor(component.text, name), frame = scalar(component.text, 'mSpriteName');
        widget.frame = frame; widget.atlasSource = atlas?.source ?? null;
        widget.spriteType = Number(scalar(component.text, 'mType', '0'));
        widget.fillAmount = Number(scalar(component.text, 'mFillAmount', '1'));
        widget.resolved = atlas?.sprites[frame] ?? null;
        if (!widget.resolved && atlas) {
          const aliases = Object.keys(atlas.sprites).filter(n => n.toLowerCase() === frame.toLowerCase());
          if (aliases.length === 1) { widget.resolved = atlas.sprites[aliases[0]]; widget.resolvedFrame = aliases[0]; }
        }
        const cachedTexture = ref(component.text, 'mTex');
        const cachedSource = guidIndex.get(cachedTexture.guid);
        if (/^Cmn_White$/i.test(frame) && cachedSource?.endsWith('.png'))
          widget.resolved = {texture:copyTexture(cachedSource).key,uv:[0,0,1,1],authoredTextureOverride:true};
        if (!widget.resolved) missing.push({scene: name, node: scalar(object.text, 'm_Name'), widget: component.id, type, frame, atlasName: scalar(component.text, 'mAtlasName'), atlasPath: scalar(component.text, 'mAtlasPath')});
      } else if (type === 'UILabel') {
        widget.text = scalar(component.text, 'mText');
        widget.maxLineWidth = Number(scalar(component.text, 'mMaxLineWidth', '0'));
        widget.effect = Number(scalar(component.text, 'mEffectStyle', '0'));
        widget.effectColor = vector(component.text, 'mEffectColor', ['r','g','b','a'], [0,0,0,1]);
      } else {
        let reference = ref(component.text, 'mTexture');
        if (!reference.guid) reference = ref(component.text, 'mTex');
        let textureSource = guidIndex.get(reference.guid);
        if (!textureSource && name === 'IntroSlPl') {
          const thisNode = scalar(object.text,'m_Name');
          if (thisNode === 'Bg_IntroSlPl00') textureSource=roots[0]+'/Resources/05_image_assets/bg/Bg_Intro00.png';
          const arthurComponent = scripts.find(c=>path.posix.basename(guidIndex.get(ref(c.text,'m_Script').guid)??'','.cs')==='ArthurImage'&&ref(c.text,'m_img').id===component.id);
          if (arthurComponent) {
            const roleOwner = scripts.find(c=>ref(c.text,'m_arthur_image').id===arthurComponent.id && scalar(c.text,'m_arthur_type'));
            const role=roleOwner ? Number(scalar(roleOwner.text,'m_arthur_type')) : 0;
            if(role>=1&&role<=4){
              const base=role===4?'test-output/order05-arthur-portrait-export-verified':'test-output/order05-role-pc-cache-export';
              textureSource=base+'/ExportedProject/Assets/resources/05_image_assets/chr82/30/'+String(role).padStart(3,'0')+'/chr82_30'+String(role).padStart(3,'0')+'000.png';
              widget.boundArthurRole=role;
              widget.resourceVersionStatus=role===4?'Published 2.0.4 PC bytes verified':'Original PC cache texture, source byte hashes retained; canonical counterpart/version relationship UNKNOWN';
            }
          }
        }
        if (textureSource && !fs.existsSync(path.join(sourceRoot,textureSource))) textureSource=null;
        if (textureSource?.endsWith('.png')) widget.resolved = {texture: copyTexture(textureSource).key, uv: [0,0,1,1]};
        else missing.push({scene: name, node: scalar(object.text, 'm_Name'), widget: component.id, type, textureReference: reference});
      }
      widgets.push(widget);
    }
    const anchor = components.find(c => path.posix.basename(guidIndex.get(ref(c.text, 'm_Script').guid) ?? '', '.cs') === 'UIAnchor');
    const uiRoot = components.find(c => path.posix.basename(guidIndex.get(ref(c.text, 'm_Script').guid) ?? '', '.cs') === 'UIRoot');
    const panel = components.find(c => path.posix.basename(guidIndex.get(ref(c.text, 'm_Script').guid) ?? '', '.cs') === 'UIPanel');
    const animation=data.find(b=>b.type===111&&ref(b.text,'m_GameObject').id===id);
    let enterAnimation=null;
    if(animation){
      const localRoot=exportRoots.find(r=>source.startsWith(r+'/'));
      const candidates=[...animation.text.matchAll(/guid:\s*([a-f0-9]{32})/g)].map(m=>guidCandidates.get(m[1])?.find(p=>p.startsWith(localRoot+'/'))??guidIndex.get(m[1])).filter(Boolean);
      let file=candidates.find(p=>/_In(?:\d|_|\.)/.test(path.posix.basename(p)));
      if(!file){const out=candidates.find(p=>/_Out(?:\d|_|\.)/.test(path.posix.basename(p)));if(out){const counterpart=out.replace('_Out','_In');if(fs.existsSync(path.join(root,counterpart)))file=counterpart;}}
      if(file)enterAnimation={source:file,...animationPose(file)};
    }
    nodes.push({id, parent: parentTransform ? ref(parentTransform.text, 'm_GameObject').id : null, name: scalar(object.text, 'm_Name'), active: scalar(object.text, 'm_IsActive', '1') === '1',
      position: vector(transform.text, 'm_LocalPosition', ['x','y','z'], [0,0,0]), scale: vector(transform.text, 'm_LocalScale', ['x','y','z'], [1,1,1]), rotation: vector(transform.text, 'm_LocalRotation', ['x','y','z','w'], [0,0,0,1]),
      anchor: anchor ? {side: Number(scalar(anchor.text, 'side','4')), relative: vector(anchor.text,'relativeOffset',['x','y'],[0,0]), pixels: vector(anchor.text,'pixelOffset',['x','y'],[0,0])} : null,
      rootHeight: uiRoot ? Number(scalar(uiRoot.text,'manualHeight','640')) : null,
      panel: panel ? {clipping: Number(scalar(panel.text,'mClipping','0')), range: vector(panel.text,'mClipRange',['x','y','z','w'],[0,0,0,0])} : null,
      enterAnimation,scripts: components.map(c => ({id:c.id, type:path.posix.basename(guidIndex.get(ref(c.text,'m_Script').guid) ?? '', '.cs'),
        method:scalar(c.text,'functionName'),role:Number(scalar(c.text,'m_arthur_type','0')),
        label:ref(c.text,'label').id,maxChars:Number(scalar(c.text,'maxChars','0'))})), widgets});
  }
  const ids = new Set(nodes.map(n => n.id));
  assert(nodes.every(n => n.parent === null || ids.has(n.parent)), `Scene parent missing: ${name}`);
  const bindings={};
  for(const script of scripts){
    for(const key of ['m_ap_time_label','m_bp_time_label','m_bp_now_label','m_bp_max_label','m_name_label','m_coin_label','m_menu_crystal_label','m_ap_label','m_bp_label']){
      const reference=ref(script.text,key).id;if(reference!=='0')bindings[key]=reference;
    }
  }
  const menuSubgroups=[];
  if(name==='Menu')for(const script of scripts){
    const kind=path.posix.basename(guidIndex.get(ref(script.text,'m_Script').guid)??'','.cs');
    const section=script.text.match(/^  m_sub_menu:\r?\n([\s\S]*?)(?=^  [a-zA-Z_]|(?![\s\S]))/m)?.[1];
    if(!section)continue;
    const groups=[...section.matchAll(/fileID:\s*(-?\d+)/g)].map(m=>scripts.find(s=>s.id===m[1])).filter(Boolean).map(s=>ref(s.text,'m_GameObject').id);
    menuSubgroups.push({owner:ref(script.text,'m_GameObject').id,type:kind,groups});
  }
  return {name, source, sourceSha256: sha(Buffer.from(text(source))), nodes,bindings,menuSubgroups,authoredLayoutPreserved: true, runtimeAccepted: false};
}
// Import the verified PC capacity prefab and only the string IDs used by its handlers.
function capacityDialog() {
  const publication = JSON.parse(text('evidence/ios-package-search/pc-entry-callback-inventory-pass2-lyd.json'));
  const { file, sha256 } = publication.dialog;
  assert.equal(sha(Buffer.from(text(file))), sha256, file);
  const definition = scene('CapacityLimit', file);
  const close = publication.dialog.dialogAnimation.find(animation => animation.defaultClip);
  assert(close && definition.nodes[0].enterAnimation, 'Capacity popup animation is missing');
  assert.equal(sha(Buffer.from(text(close.file))), close.sha256, close.file);
  const opening = publication.dialog.dialogAnimation.find(animation => animation.file === definition.nodes[0].enterAnimation.source);
  assert(opening && sha(Buffer.from(text(opening.file))) === opening.sha256, 'Capacity popup opening animation differs');
  definition.closeAnimation = close.file;
  const common = roots[0] + '/Resources/03_ui_assets/atlas/Cmn5.prefab';
  definition.capacityDisabledButton = atlasCache.get(common)?.sprites.Cmn_Btn21_02;
  assert(definition.capacityDisabledButton, 'Authored disabled button frame is missing');
  definition.capacityButtons = publication.dialog.notifications.map(event => ({
    control: event.objectId,
    callback: event.callback,
  }));
  const copy = publication.capacityCopy;
  const table = text(copy.file);
  assert.equal(sha(Buffer.from(table)), copy.sha256, copy.file);
  const closeLabel = /^100,0,12,([^,\r\n]+)/m.exec(table)?.[1];
  assert(closeLabel);
  definition.capacityCopy = { close: closeLabel };
  for (const row of copy.rows) definition.capacityCopy[row.stringId] = row.text;
  assert.deepEqual(Object.keys(definition.capacityCopy).sort(), ['1', '2', '3', '4', '42', '5', '52', 'close']);
  assert.equal(missing.filter(widget => widget.scene === 'CapacityLimit').length, 0);
  return definition;
}

// Project the original two-step expansion window and the verified Chinese price/result strings.
function capacityPurchaseDialog() {
  const file = purchaseRoot + '/resources/03_ui_assets/cmn/Cmn_WindowBuy02.prefab';
  assert.equal(sha(Buffer.from(text(file))), 'a41d7909344028f99f0c7ffe6fa26598475ec5f60157b720a8eb5931474fc742');
  const result = scene('CardCapacityPurchase', file);
  assert.equal(missing.filter(widget => widget.scene === result.name).length, 0);
  const ids = ['215,60,0', '215,60,1', '215,60,2', '215,62,0', '215,62,1', '215,62,2', '215,62,3', '215,63,0', '100,0,12'];
  const table = text(capacityRoot + '/resources/settings/str_table.csv.txt');
  const rows = new Map();
  for (const m of table.matchAll(/^(\d+,\d+,\d+),([^,\r\n]+)/gm))
    if (ids.includes(m[1])) rows.set(m[1], m[2]);
  assert.equal(rows.size, ids.length);
  result.purchaseCopy = Object.fromEntries(rows);
  return result;
}

// Load the shared official card and skill rows for archive filters and icon rendering.
function pastQuestTables() {
  const file = 'test-output/order06-ci/ios-client/Assets/Recovery/Combat/CombatTables.json';
  const data = text(file);
  assert.equal(sha(Buffer.from(data)), 'f69af8be21c9b4afa0e823d89f48908f12e8b729e4cef4ed574a640e960fb1cb');
  const snapshot = JSON.parse(data);
  const tables = new Map(snapshot.tables.map(table => [table.name, table.text]));
  const enums = new Map(snapshot.enums.map(family => [family.name, new Map(family.values.map(item => [item.name, item.value]))]));
  // Preserve quoted comma fields while extracting the same columns as the native accessors.
  const rows = name => tables.get(name).split(/\r?\n/).filter(line => /^\d+,/.test(line))
    .map(line => [...line.matchAll(/(?:^|,)((?:"[^"]*"|[^",])*)(?=,|$)/g)].map(match => match[1]));
  const skills = new Map();
  for (const name of ['skill_player.csv', 'skill_player_alchemist.csv'])
    for (const row of rows(name))
      if (!skills.has(Number(row[0]))) skills.set(Number(row[0]), row);
  return { rows, skills, enums };
}

const publishedMasterRoot = 'test-output/order06-ci/test-output/order06-pc-release-metadata-lyd/resource-set/_local/control/server/';

// Load one copy of the published archive groups for both card icons and details.
function pastQuestArchiveGroups() {
  const archive = text(publishedMasterRoot + 'cn602-battle-runtime-master.json');
  assert.equal(sha(Buffer.from(archive)), 'faeac09193b14619b4d4bef4145648dde38c9643f4b9ad663c98fcd39ecf80eb');
  return JSON.parse(archive).past_boss_groups;
}

// Match the published reward and material card IDs to verified level-one CardInfo data.
function archiveCardDetailCards() {
  const groups = pastQuestArchiveGroups();
  const ids = new Set(groups.flatMap(group => [...group['7'], ...group['8']])
    .filter(Boolean).map(id => id & 0x7fffffff));
  const { rows } = pastQuestTables();
  const cards = new Map(['card.csv', 'card_alchemist.csv'].flatMap(rows).map(row => [Number(row[0]), row]));
  // Keep CSV strings intact when a name or title contains commas or escaped quotes.
  const label = value => value.startsWith('"') ? value.slice(1, -1).replaceAll('""', '"') : value;
  return Object.fromEntries([...ids].sort((left, right) => left - right).map(id => {
    const card = cards.get(id);
    assert(card, 'Archive card ' + id);
    const integers = [35, 9, 10, 13, 16, 19].map(index => card[index]);
    assert(integers.every(value => /^\d+$/.test(value)), 'Invalid archive card values ' + id);
    const [maxLevel, cost, hp, physicalDamage, magicDamage, recovery] = integers.map(Number);
    return [id, { name: label(card[5]), title: label(card[4]), maxLevel, cost, levelOne: { hp, physicalDamage, magicDamage, recovery } }];
  }));
}

// Read the normal skill's attribute and Arthur skill's role from the verified PC tables.
function pastQuestCardTraits() {
  const { rows, skills, enums } = pastQuestTables();
  const attributes = enums.get('ATTR'), roles = enums.get('JOB_TYPE');
  const cards = {};
  for (const name of ['card.csv', 'card_alchemist.csv'])
    for (const row of rows(name)) {
      const normal = skills.get(Number(row[38]));
      const arthur = skills.get(Number(row[39]));
      cards[row[0]] = (attributes.get(normal?.[11]) ?? 0) * 8 + (roles.get(arthur?.[12]) ?? 0);
    }
  return cards;
}

// Restore both original search windows, including the colliders attached to the button owners.
function pastQuestSearchDialogs() {
  const catalog = [
    { name: 'PastQuestSearch', path: 'teamlo/TeamLo_PastBossWindowSetup', close: 'Cmn_Pop_Out_00',
      hash: '4fde16ff22a60bb311f8629f7d3b56ee185debe328844a56af0897734f5a5ba9' },
    { name: 'PastQuestSearchPicker', path: 'cmn/Cmn_WindowPicker', close: 'Cmn_Pop_Out_00_0',
      hash: '763f2a82c63bd5c3c5a97cf859dfc0fa912eeee3d38daeaab5527ff146620aa5' }
  ];
  return catalog.map(entry => {
    const file = archiveSearchRoot + '/resources/03_ui_assets/' + entry.path + '.prefab';
    const definition = scene(entry.name, file);
    assert.equal(definition.sourceSha256, entry.hash, file);
    assert.equal(missing.filter(widget => widget.scene === entry.name).length, 0, file);
    if (entry.name === 'PastQuestSearch') {
      definition.cardTraits = pastQuestCardTraits();
      const originalCopy = JSON.parse(text('evidence/ios-package-search/pc-entry-callback-inventory-pass2-lyd.json')).capacityCopy;
      const table = text(originalCopy.file);
      assert.equal(sha(Buffer.from(table)), originalCopy.sha256, originalCopy.file);
      const heading = new Set([10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 22]);
      const matches = [...table.matchAll(/^30004,([123]),(\d+),([^,\r\n]+),\r?$/gm)];
      const copy = group => Object.fromEntries(matches.filter(row => Number(row[1]) === group &&
        (group !== 1 || heading.has(Number(row[2])))).map(row => [row[2], row[3]]));
      definition.searchCopy = { labels: copy(1), attributes: copy(2), roles: copy(3) };
      assert.equal(Object.keys(definition.searchCopy.labels).length, heading.size, 'Search label count');
      assert.equal(Object.keys(definition.searchCopy.attributes).length, 20, 'Search attribute label count');
      assert.equal(Object.keys(definition.searchCopy.roles).length, 5, 'Search role label count');
      // TeamSlStPastBossFilter adds this literal to the role dictionary after the string-table rows.
      definition.searchCopy.roles[5] = '炼金';
    }
    const open = definition.nodes[0].enterAnimation;
    assert(open, 'Missing original opening clip: ' + file);
    const sourceClose = archiveSearchRoot + '/AnimationClip/' + entry.close + '.anim';
    const commonOpen = capacityRoot + '/AnimationClip/Cmn_Pop_In_00.anim';
    const commonClose = capacityRoot + '/AnimationClip/Cmn_Pop_Out_00.anim';
    assert.equal(sha(Buffer.from(text(open.source))), sha(Buffer.from(text(commonOpen))), open.source);
    assert.equal(sha(Buffer.from(text(sourceClose))), sha(Buffer.from(text(commonClose))), sourceClose);
    // The two exports use the same clip bytes. Reference the already packaged common tracks.
    definition.authoredAnimations = { open: open.source, close: sourceClose };
    open.source = commonOpen;
    definition.closeAnimation = commonClose;

    const colliderByNode = new Map(blocks(file).filter(block => block.type === 65)
      .map(block => [ref(block.text, 'm_GameObject').id, block.text]));
    for (const node of definition.nodes) {
      const collider = colliderByNode.get(node.id);
      if (!collider || scalar(collider, 'm_Enabled') === '0') continue;
      node.hitBox = {
        center: vector(collider, 'm_Center', ['x', 'y', 'z'], [0, 0, 0]),
        size: vector(collider, 'm_Size', ['x', 'y', 'z'], [0, 0, 0])
      };
    }
    return definition;
  });
}

// Read the actual Card20 prefab slots and resolve the card master against the linked sprite sheets.
function pastQuestMaterialCardIcon() {
  const directory = archiveMaterialRoot + '/resources/03_ui_assets/card';
  const prefab = directory + '/Card20_00.prefab';
  const prefabHash = 'b2818d6b17c7b386f815b72a02cca58051ce5bb874e92b40169c7444c73ca023';
  assert.equal(sha(Buffer.from(text(prefab))), prefabHash);
  const data = blocks(prefab);
  const byId = new Map(data.map(block => [block.id, block]));
  const byOwner = new Map(data.filter(block => block.type === 4).map(block => [ref(block.text, 'm_GameObject').id, block.text]));
  const controller = data.find(block => ref(block.text, 'm_frame_icon').id !== '0').text;
  const rarity = byId.get(ref(controller, 'm_rarity_icon').id).text;

  // Export geometry from the component's own GameObject and pivot, including the seven authored star slots.
  const slot = id => {
    const widget = byId.get(id).text;
    const owner = ref(widget, 'm_GameObject').id;
    const transform = byOwner.get(owner);
    return {
      name: scalar(byId.get(owner).text, 'm_Name'),
      position: vector(transform, 'm_LocalPosition', ['x', 'y', 'z'], [0, 0, 0]),
      scale: vector(transform, 'm_LocalScale', ['x', 'y', 'z'], [1, 1, 1]),
      pivot: Number(scalar(widget, 'mPivot', '4')),
      depth: Number(scalar(widget, 'mDepth', '0')),
      templateFrame: scalar(widget, 'mSpriteName'),
    };
  };
  const shapes = Object.fromEntries(Object.entries({
    portrait: 'm_img', frame: 'm_frame_icon', emblem: 'm_emblem_icon', job: 'm_job_icon', stars: 'm_rarity_icon'
  }).map(([name, field]) => [name, slot(ref(controller, field).id)]));
  const starSection = /  star_sprite_num:\r?\n([\s\S]*?)(?=^  max_width:)/m.exec(rarity)[1];
  const starSlots = [...starSection.matchAll(/fileID: (\d+)/g)].map(match => slot(match[1]));
  assert.equal(starSlots.length, 7);
  assert.equal(scalar(rarity, 'align_flag'), '1');
  const primaryAtlas = readAtlas(directory + '/atlas/Card20.prefab');
  const frameAtlas = readAtlas(directory + '/atlas/Card20_2.prefab');
  assert.equal(primaryAtlas.texture.sha256, '6719bc4e6047f94fe951a601453f6c806112ab1c37f03e8eb9dd4b26111aee07');
  assert.equal(frameAtlas.texture.sha256, 'b16cb1121394a28f0517eb5041b0ad8a4d9bd32e18ef44372e51e153039a191e');
  const sprites = {};
  for (const entry of Object.entries({ ...primaryAtlas.sprites, ...frameAtlas.sprites }))
    if (/^Card20_(Frame_|Emblem_\d|Job_|Bottom_03_(?:0[789]|1[01])$)/.test(entry[0])) sprites[entry[0]] = entry[1];

  const progression = text(publishedMasterRoot + 'cn602-card-runtime-master.json');
  assert.equal(sha(Buffer.from(progression)), 'a8c237ec64135d8d57c5f306431c8c37132a54e6f4a1ff7f0a9f4cac24e92bce');
  const published = pastQuestArchiveGroups();
  const ids = new Set(published.flatMap(group => group['8']).filter(Boolean).map(id => id & 0x7fffffff));
  assert.equal(ids.size, 317);
  const transitions = new Map();
  for (const entry of JSON.parse(progression).evolution_transitions) {
    if (!transitions.has(entry.from_cardid)) transitions.set(entry.from_cardid, []);
    transitions.get(entry.from_cardid).push(entry);
  }

  const {rows, skills, enums} = pastQuestTables();
  const attrib = enums.get('ATTR'), jobs = enums.get('ARTHUR_TYPE'), rarities = enums.get('RARITY');
  const cards = new Map(['card.csv', 'card_alchemist.csv'].flatMap(rows).map(row => [Number(row[0]), row]));
  const rank = id => rarities.get(cards.get(id)?.[7]) ?? 0;
  const paths = id => (transitions.get(id) ?? []).filter(entry => entry.to_cardid !== id && rank(entry.to_cardid) > 0);
  // A terminal evolution follows its limit steps. Reversible evolutions have to be visited only once.
  function maxRank(id) {
    const visited = new Set();
    const queue = [id];
    let maximum = 0;
    for (let index = 0; index < queue.length; index++) {
      const current = queue[index];
      if (visited.has(current)) continue;
      visited.add(current);
      maximum = Math.max(maximum, rank(current));
      const entries = paths(current);
      const regular = entries.some(entry => entry.evolution_type < 3);
      queue.push(...entries.filter(entry => regular || entry.evolution_type === 3).map(entry => entry.to_cardid));
    }
    return maximum;
  }
  // The desktop checks the last ordinary and god destinations when assigning a limit-break frame.
  function lastRankPath(id, type) {
    const visited = new Set();
    while (!visited.has(id)) {
      visited.add(id);
      const edge = paths(id).find(entry => entry.evolution_type === type);
      if (!edge) break;
      id = edge.to_cardid;
    }
    return id;
  }
  const limit = id => paths(id).some(entry => entry.evolution_type === 3);
  const starColor = new Map([['', 8], ['PURPLE', 9], ['RED', 11]]);
  const digits = number => String(number).padStart(2, '0');
  const profiles = {};
  for (const id of ids) {
    const card = cards.get(id);
    assert(card, String(id));
    const normal = skills.get(Number(card[38]));
    const bonus = skills.get(Number(card[39]));
    const role = jobs.get(bonus?.[12]) ?? 0;
    const frameRank = rank(id) === 8 ? 7 : rank(id);
    const hasLimit = limit(id) || limit(lastRankPath(id, 0)) || limit(lastRankPath(id, 1));
    const frame = 'Card20_Frame_' + digits(frameRank) + ((frameRank === 5 || frameRank === 6) && hasLimit ? '_01' : '');
    const job = 'Card20_Job_' + digits(role === 0 || role === 5 ? 99 : role);
    const color = starColor.get(card[8]);
    const base = Number(card[1]);
    assert(color != null, id + ' ' + card[8]);
    const emblem = entry => 'Card20_Emblem_' + digits(attrib.get(entry?.[11]) ?? 0);
    profiles[id] = {
      frame, job, role, normalEmblem: emblem(normal), bonusEmblem: bonus ? emblem(bonus) : null,
      rarity: rank(id), maxRarity: Math.min(starSlots.length, maxRank(base) || rank(id)),
      star: 'Card20_Bottom_03_' + digits(color)
    };
    assert(sprites[frame] && sprites[job] && sprites[profiles[id].star], String(id));
  }
  return {
    prefab, prefabHash, sprites, shapes, starSlots, profiles,
    starSpacing: Number(scalar(rarity, 'space_width')),
    starWidth: Number(scalar(rarity, 'max_width')),
    activeColor: vector(controller, 'm_enable_color', ['r','g','b','a'], [1, 1, 1, 1]),
    filteredColor: vector(controller, 'm_filter_color', ['r','g','b','a'], [1, 1, 1, 1])
  };
}

// Restore the original material popup and the DynamicList geometry used by its controller.
function pastQuestMaterialDialog() {
  const file = archiveMaterialRoot + '/resources/03_ui_assets/teamslst/TeamSlSt_CanGuaiLi.prefab';
  const definition = scene('PastQuestMaterial', file);
  assert.equal(definition.sourceSha256, 'd46d763bb2645a52d069e23e215d41e11e4c3db9b8705122a9bf4c7ac3bd034f');
  assert.equal(missing.filter(widget => widget.scene === definition.name).length, 0);
  const asset = blocks(file);
  const list = asset.find(block => scalar(block.text, 'm_item_count_x') === '4');
  const cell = asset.find(block => ref(block.text, 'cardIconLink').id !== '0');
  const closeMessage = asset.find(block => scalar(block.text, 'functionName') === 'OnClickClose');
  assert(list && cell && closeMessage);
  const close = ref(closeMessage.text, 'm_GameObject').id;
  const collider = asset.find(block => block.type === 65 && ref(block.text, 'm_GameObject').id === close);
  assert(collider && scalar(collider.text, 'm_Enabled') === '1');
  definition.nodes.find(node => node.id === close).hitBox = {
    center: vector(collider.text, 'm_Center', ['x', 'y', 'z'], [0, 0, 0]),
    size: vector(collider.text, 'm_Size', ['x', 'y', 'z'], [0, 0, 0])
  };
  definition.materialGrid = {
    list: ref(list.text, 'm_GameObject').id, cell: ref(cell.text, 'm_GameObject').id, close,
    columns: Number(scalar(list.text, 'm_item_count_x')),
    area: vector(list.text, 'm_size', ['x', 'y'], [0, 0]),
    offset: vector(list.text, 'm_base_pos', ['x', 'y'], [0, 0]),
    spacing: vector(list.text, 'm_margin', ['x', 'y'], [0, 0]),
    cellSize: vector(cell.text, 'm_size', ['x', 'y'], [0, 0]),
    cellHitSize: vector(cell.text, 'm_hit_size', ['x', 'y'], [0, 0])
  };
  const copy = JSON.parse(text('evidence/ios-package-search/pc-entry-callback-inventory-pass2-lyd.json')).capacityCopy;
  const table = text(copy.file);
  assert.equal(sha(Buffer.from(table)), copy.sha256);
  const title = /^30004,1,23,([^,\r\n]+)/m.exec(table)?.[1];
  assert(title);
  const label = definition.nodes.flatMap(node => node.widgets).find(widget => widget.id === '114320256170494724');
  assert(label?.kind === 'UILabel');
  label.text = title;
  const open = definition.nodes[0].enterAnimation;
  assert(open);
  const sourceClose = archiveMaterialRoot + '/AnimationClip/Cmn_Pop_Out_00_0.anim';
  const commonOpen = capacityRoot + '/AnimationClip/Cmn_Pop_In_00.anim';
  const commonClose = capacityRoot + '/AnimationClip/Cmn_Pop_Out_00.anim';
  assert.equal(sha(Buffer.from(text(open.source))), sha(Buffer.from(text(commonOpen))), open.source);
  assert.equal(sha(Buffer.from(text(sourceClose))), sha(Buffer.from(text(commonClose))), sourceClose);
  definition.authoredAnimations = { open: open.source, close: sourceClose };
  open.source = commonOpen;
  definition.closeAnimation = commonClose;
  definition.materialCardIcon = pastQuestMaterialCardIcon();
  return definition;
}

// Project the original shared CardInfo scene with its colliders, original motion and serialized bindings.
function cardDetailScene() {
  const raw = 'test-output/order06-09-resource-cohort/inputs/main_c/scenes/scene_cardinfo.dat';
  const bytes = fs.readFileSync(path.join(sourceRoot, raw));
  const expected = '2f2c0c7af3ebcdb9cb32915a94e64b8ee6e88555dfb7ccb75c694af631cc3aa1';
  assert.equal(bytes.length, 352527, raw);
  assert.equal(sha(bytes), expected, raw);
  const source = cardDetailRoot + '/resources/scenes/CardInfo.prefab';
  const definition = scene('CardDetail', source);
  assert.equal(definition.sourceSha256, '9b0045fedfd21a49be9bd4a29320e14875512ed36627706db17a06264e587d80');
  const asset = blocks(source);
  const nodes = new Map(definition.nodes.map(node => [node.id, node]));
  for (const block of asset.filter(block => block.type === 65)) {
    const node = nodes.get(ref(block.text, 'm_GameObject').id);
    assert(node);
    const hit = {
      enabled: scalar(block.text, 'm_Enabled', '1') === '1',
      center: vector(block.text, 'm_Center', ['x','y','z'], [0,0,0]),
      size: vector(block.text, 'm_Size', ['x','y','z'], [0,0,0])
    };
    (node.colliders ??= []).push(hit);
  }
  // Preserve ButtonEvents owners, target IDs and trigger names for context-specific runtime bindings.
  const events = [];
  for (const block of asset.filter(block => block.type === 114)) {
    const owner = ref(block.text, 'm_GameObject').id;
    const enabled = scalar(block.text, 'm_Enabled', '1') === '1';
    const sections = block.text.split(/^  ([a-z]+)_evt: *\r?$/m);
    for (let index = 1; index < sections.length; index += 2) {
      const body = sections[index + 1].split(/^  [a-z_]+:/m)[0];
      for (const [,target,method] of body.matchAll(/^    - target: \{fileID: (\d+)\}\r?\n      func_name: *(\S+)\s*$/gm))
        events.push({ owner, target, trigger: sections[index], method, enabled });
    }
    const method = scalar(block.text, 'functionName');
    if (method) events.push({ owner, target: ref(block.text, 'target').id, trigger: scalar(block.text, 'trigger'), method, enabled });
  }
  assert.equal(events.length, [...text(source).matchAll(/^      func_name: +\S/gm)].length);
  assert.equal(events.length, 23);
  const components = new Map(asset.map(block => [block.id, block]));
  const controller = asset.find(block => ref(block.text, 'm_status').id !== '0' && ref(block.text, 'm_profile').id !== '0').text;
  // Keep the member names of the original status and profile controllers alongside exact node/widget IDs.
  const bindings = {};
  for (const name of ['m_status', 'm_profile', 'm_enlargedimg']) {
    const member = components.get(ref(controller, name).id);
    assert(member);
    const fields = {};
    let group = '';
    for (const line of member.text.split(/\r?\n/)) {
      const heading = /^  (\w+):$/.exec(line);
      if (heading) group = heading[1];
      const target = /^(  |    )(\w+): \{fileID: (\d+)\}$/.exec(line);
      if (!target || target[3] === '0') continue;
      const [,indent,field,id] = target;
      const related = components.get(id);
      const node = related?.type === 1 ? id : related ? ref(related.text, 'm_GameObject').id : null;
      if (node && nodes.has(node)) fields[indent.length === 4 ? group + '.' + field : field] = { node, component: id };
    }
    bindings[name] = { node: ref(member.text, 'm_GameObject').id, fields };
  }
  definition.cardDetailBindings = bindings;
  definition.cardDetailCards = archiveCardDetailCards();
  // The two archive entry points open CardInfo at level one. Resolve its real NumberTipSpriteLong frame.
  const digit = nodes.get('1806657225351454').widgets[0];
  const levelOne = readAtlas(digit.atlasSource).sprites.Num_110_1;
  assert.equal(levelOne.texture, digit.resolved.texture);
  definition.cardDetailLevelDigit = levelOne;
  // The two archive routes both pass animation index zero and retain the Profile and Back actions.
  const animations = cardDetailRoot + '/AnimationClip/';
  const open = animations + 'CardInfo_Fade_In_00_0.anim';
  const close = animations + 'CardInfo_Fade_Out_00_0.anim';
  definition.nodes.find(node => node.name === 'CardInfo_Window').enterAnimation = { source: open, ...animationPose(open) };
  definition.closeAnimation = close;
  definition.detailCloseClips = [
    { owner: 'CardInfo_Window', source: close },
    { owner: 'CardInfo_SideBtn', source: animations + 'Cmn_Std_Out02_00_9.anim' },
    { owner: 'CardInfo_BackBtn', source: animations + 'Cmn_Std_Out02_00_9.anim' },
    { owner: 'CardInfo_Enlarged', source: animations + 'Cmn_Fade_Out_00_1.anim' },
    { owner: 'CardInfo_Filter', source: animations + 'Cmn_Fade_Out_00_1.anim' }
  ];
  definition.cardDetailControls = events;
  definition.publishedBundle = { name: 'main_c/scenes/scene_cardinfo.dat', bytes: bytes.length, sha256: expected };
  definition.missing = missing.filter(entry => entry.scene === definition.name);
  assert.equal(definition.nodes.length, 235);
  return definition;
}

if (archiveMaterialOnly || cardDetailOnly) {
  const target = path.join(root, output, 'OriginalScenes.json');
  const existing = JSON.parse(fs.readFileSync(target, 'utf8'));
  const dialog = cardDetailOnly ? cardDetailScene() : pastQuestMaterialDialog();
  existing.definitions = existing.definitions.filter(item => item.name !== dialog.name).concat(dialog);
  const existingTextures = new Map(existing.textures.map(texture => [texture.key, texture]));
  for (const texture of textures.values()) {
    const previous = existingTextures.get(texture.key);
    if (previous) assert.equal(previous.sha256, texture.sha256, texture.key);
    else existing.textures.push(texture);
  }
  fs.writeFileSync(target, JSON.stringify(existing, null, 2) + '\n');
  console.log(JSON.stringify({ name: dialog.name, objects: dialog.nodes.length, source: dialog.source }));
  process.exit(0);
}

if (archiveSearchOnly) {
  const target = path.join(root, output, 'OriginalScenes.json');
  const existing = JSON.parse(fs.readFileSync(target, 'utf8'));
  const restored = pastQuestSearchDialogs();
  const common = new Map(existing.textures.map(texture => [texture.key, texture]));
  for (const texture of textures.values()) assert.equal(common.get(texture.key)?.sha256, texture.sha256, texture.key);
  const names = new Set(restored.map(definition => definition.name));
  existing.definitions = existing.definitions.filter(definition => !names.has(definition.name)).concat(restored);
  fs.writeFileSync(target, JSON.stringify(existing, null, 2) + '\n');
  console.log(JSON.stringify(restored.map(dialog => ({ name: dialog.name, objects: dialog.nodes.length, source: dialog.source }))));
  process.exit(0);
}

if (capacityOnly) {
  const target = path.join(root, output, 'OriginalScenes.json');
  const existing = JSON.parse(fs.readFileSync(target, 'utf8'));
  const dialog = capacityDialog();
  const common = new Map(existing.textures.map(texture => [texture.key, texture]));
  for (const texture of textures.values()) assert.equal(common.get(texture.key)?.sha256, texture.sha256, texture.key);
  existing.definitions = existing.definitions.filter(definition => definition.name !== dialog.name);
  const purchase = capacityPurchaseDialog();
  existing.definitions = existing.definitions.filter(definition => definition.name !== purchase.name);
  existing.definitions.push(dialog, purchase);
  fs.writeFileSync(target, JSON.stringify(existing, null, 2) + '\n');
  console.log(JSON.stringify({ name: dialog.name, objects: dialog.nodes.length, buttons: dialog.capacityButtons.length, source: dialog.source }));
  process.exit(0);
}

const definitions = [
  scene('Title', roots[0] + '/Scene/Title.unity'),
  scene('IntroSlPl', roots[0] + '/Scene/IntroSlPl.unity'),
  scene('Home', roots[0] + '/Scene/Home.unity'),
  scene('Menu', roots[1] + '/resources/scenes/Menu.prefab'),
  scene('Message', roots[0] + '/Resources/03_ui_assets/cmn/Cmn_Window01.prefab'),
  scene('Confirm', roots[0] + '/Resources/03_ui_assets/cmn/Cmn_Window02.prefab'),
  scene('ServerList', roots[0] + '/Resources/03_ui_assets/cmn/Cmn_ServerListWindow.prefab'),
  scene('Download', roots[0] + '/Resources/03_ui_assets/cmn/Cmn_DownloadBar.prefab'),
  capacityDialog(),
  capacityPurchaseDialog(),
  ...pastQuestSearchDialogs()
];
// Index the expanded export after the other scenes so its duplicate GUIDs stay local to this dialog.
exportRoots.push(archiveMaterialRoot);
visit(archiveMaterialRoot);
definitions.push(pastQuestMaterialDialog());
exportRoots.push(cardDetailRoot);
visit(cardDetailRoot);
definitions.push(cardDetailScene());
// Additional textures are real scene sources, never generated stand-ins.
const cover = roots[0] + '/Texture2D/TitleDefault.png';
const titleCover = fs.existsSync(path.join(root, cover)) ? copyTexture(cover).key : null;
const result = {schemaVersion:1, sourceVersions:{builtin:'Original Windows reconstruction 2.0.4 inputs; not official 6.0.2 method bodies', menu:'Read-only existing Windows resource cache; exact published 2.0.4 PC-platform counterparts verified in order05-scene-resource-inputs.json'},
  definitions, textures:[...textures.values()], titleCover, missing, requiredHomeDependencies:['default home_01000 background and corresponding original scene/materials','navi type 0 uathach model/textures/compatible Live2D rendering'],
  worldResourceDescriptor:'recovery/world.dat:originalworld',originalSceneResourcesPrepared:fs.existsSync(path.join(root,'ios-client/Assets/Recovery/OriginalWorldContent/OriginalWorld.json')),
  originalSceneRestorationComplete:false, deviceVerified:false};
fs.writeFileSync(path.join(root, output, 'OriginalScenes.json'), JSON.stringify(result,null,2)+'\n');
const report = {checkedAt:new Date().toISOString(), sourceFiles:[...origins.values()], scenes:definitions.map(d=>({name:d.name,nodes:d.nodes.length,widgets:d.nodes.flatMap(n=>n.widgets).length})),
  copiedTextures:textures.size, missingWidgetDependencies:missing, requiredHomeDependencies:result.requiredHomeDependencies,
  layoutAndAppearance:'Original transforms, hierarchy, pivot, color, depth, atlas rectangles and serialized text. No invented dashboard or diagnostic form.',
  runtimeAccepted:false, deviceVerified:false, ready:false, scriptSha256:sha(fs.readFileSync(fileURLToPath(import.meta.url)))};
fs.writeFileSync(path.join(root,'evidence/ios-package-search/order05-original-scene-preparation.json'),JSON.stringify(report,null,2)+'\n');
console.log(JSON.stringify({scenes:report.scenes,textures:report.copiedTextures,missingWidgets:missing.length,ready:false}));
