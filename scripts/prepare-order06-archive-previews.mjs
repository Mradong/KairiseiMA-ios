import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const worktree = fileURLToPath(new URL('../', import.meta.url));
const source = path.resolve(process.argv[2] ?? path.join(worktree, '../..'));
const delivery = 'test-output/order05a-local-delivery-3a8dd5dbb2c7ba65-lyd/';
const archivePath = 'test-output/order06-ci/test-output/order06-pc-release-metadata-lyd/resource-set/_local/control/server/cn602-battle-runtime-master.json';

// Pin the original catalog, the PC object index and the matching delivered iOS object map.
function verifiedJson(relative, expected) {
  const bytes = fs.readFileSync(path.join(source, relative));
  assert.equal(createHash('sha256').update(bytes).digest('hex'), expected, relative);
  return JSON.parse(bytes.toString('utf8'));
}

const archiveHash = 'faeac09193b14619b4d4bef4145648dde38c9643f4b9ad663c98fcd39ecf80eb';
const indexHash = 'e566920974c833bf95b3b8d838b36f3640225881a5871d577fc012a42b731b52';
const mapHash = 'be5c46e4b48a5c00a761fd5b4ae740cea3a7ccece46886adfb75a89cdf628646';
const manifestHash = '5c68b58f8a9be4c2abab4e0071f1d773c2dbe6384c250cee60e4d41be2a29033';
const archive = verifiedJson(archivePath, archiveHash).past_boss_groups;
const pc = verifiedJson('test-output/order05a-pc-object-index-lyd.json', indexHash);
const deliveryMap = verifiedJson(delivery + 'pc-ios-address-map-lyd.json', mapHash);
const manifest = verifiedJson(delivery + 'client-manifest.json', manifestHash);
assert.equal(deliveryMap.contentId, manifest.contentId);
assert.equal(deliveryMap.pcManifestSha256, pc.manifestSha256);
const wanted = new Set(archive.flatMap(group => group['13'].map(boss => boss['9'])));
assert(!wanted.has(0) && [...wanted].every(id => Number.isSafeInteger(id) && id > 0));
const bgAddress = 'assets/resources/05_image_assets/bg/bg_cmn01.png';
const pcAddress = new Map();
for (const bundle of pc.bundles) {
  const classes = new Map(bundle.serialized.objects);
  for (const object of bundle.serialized.addresses) {
    const match = /\/chr(10|60)_(\d+)\.pvr$/.exec(object.address);
    if (object.address !== bgAddress && (!match || !wanted.has(Number(match[2])))) continue;
    assert.equal(classes.get(object.pathId), 28, object.address);
    assert.equal(object.fileId, 0, object.address);
    assert(!pcAddress.has(object.address), object.address);
    pcAddress.set(object.address, { bundle: bundle.name, pathId: object.pathId });
  }
}

const iosBundles = new Set(manifest.bundles.map(bundle => bundle.name));
const portraits = new Map();
let background;
for (const bundle of deliveryMap.bundles) {
  for (const asset of bundle.addresses) {
    const original = pcAddress.get(asset.address);
    if (!original) continue;
    assert.equal(bundle.pcBundle, original.bundle, asset.address);
    assert.equal(asset.sourcePathId, original.pathId, asset.address);
    assert(asset.classId === 28 && iosBundles.has(bundle.iosBundle) && asset.iosPathId, asset.address);
    const reference = [bundle.iosBundle, asset.address];
    if (asset.address === bgAddress) {
      background = reference;
      continue;
    }
    const [, kind, id] = /\/chr(10|60)_(\d+)\.pvr$/.exec(asset.address);
    if (!portraits.has(Number(id))) portraits.set(Number(id), {});
    const portrait = portraits.get(Number(id));
    assert(!portrait[kind], asset.address);
    portrait[kind] = reference;
  }
}
assert(background, bgAddress);
const entries = {};
let primary = 0;
for (const id of [...wanted].sort((a, b) => a - b)) {
  const variants = portraits.get(id);
  assert(variants?.['10'], String(id));
  if (variants['60']) primary++;
  entries[id] = variants['60'] ?? variants['10'];
}

const output = path.join(worktree, 'ios-client/Assets/Recovery/OriginalWorkContent/OriginalEnemyPortraits.json');
const existing = JSON.parse(fs.readFileSync(output, 'utf8'));
assert.equal(existing.objectIndexSha256, indexHash);
existing.archivePreviews = { archiveHash, mapHash, manifestHash, background, portraits: entries };
const detail = appendCardDetails(existing);
fs.writeFileSync(output, JSON.stringify(existing) + '\n');
console.log(JSON.stringify({ groups: archive.length, difficulties: archive.reduce((sum, group) => sum + group['13'].length, 0),
  pictures: wanted.size, primary, fallback: wanted.size - primary, background, ...detail }));

// Build the shared detail view's original portrait addresses from the same verified publication.
function appendCardDetails(existing) {
  const art = JSON.parse(fs.readFileSync(path.join(worktree, 'ios-client/Assets/Recovery/OriginalWorkContent/OriginalCards.json'), 'utf8')).cards;
  const ids = new Set(archive.flatMap(group => [...group['7'], ...group['8']]).filter(Boolean).map(id => id & 0x7fffffff));
  const pictures = new Set([...ids].map(id => {
    assert(art[id], String(id));
    return art[id].normalPicture;
  }));
  const backgroundAddress = 'assets/resources/05_image_assets/bg/bg_cardinfo00.png';
  const detailPicture = address => /\/chr(10|20|60)_(\d+)\.pvr$/.exec(address);
  const assets = new Map();
  for (const bundle of pc.bundles) {
    const classes = new Map(bundle.serialized.objects);
    for (const asset of bundle.serialized.addresses) {
      const match = detailPicture(asset.address);
      if (asset.address !== backgroundAddress && (!match || !pictures.has(Number(match[2])))) continue;
      assert.equal(classes.get(asset.pathId), 28, asset.address);
      assert.equal(asset.fileId, 0, asset.address);
      assert(!assets.has(asset.address), asset.address);
      assets.set(asset.address, { bundle: bundle.name, pathId: asset.pathId });
    }
  }
  const table = {};
  let background;
  for (const bundle of deliveryMap.bundles) {
    for (const asset of bundle.addresses) {
      const target = assets.get(asset.address);
      if (!target) continue;
      assert.equal(bundle.pcBundle, target.bundle, asset.address);
      assert.equal(asset.sourcePathId, target.pathId, asset.address);
      assert(asset.classId === 28 && iosBundles.has(bundle.iosBundle) && asset.iosPathId, asset.address);
      const reference = [bundle.iosBundle, asset.address];
      if (asset.address === backgroundAddress) {
        background = reference;
        continue;
      }
      const [,kind,picture] = detailPicture(asset.address);
      const entry = table[picture] ??= {};
      assert(!entry[kind], asset.address);
      entry[kind] = reference;
    }
  }
  assert(background, backgroundAddress);
  assert.equal(Object.keys(table).length, pictures.size);
  assert(Object.values(table).every(entry => entry[10] && entry[20]));
  existing.archiveCardDetails = { archiveHash, mapHash, manifestHash, background, portraits: table };
  return { detailCards: ids.size, detailPictures: pictures.size, detailLarge: Object.values(table).filter(entry => entry[60]).length };
}
