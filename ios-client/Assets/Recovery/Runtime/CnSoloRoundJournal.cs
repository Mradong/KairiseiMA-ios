using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Kairisei.Recovery
{
    // Only one session can advance a given opening. An intent is durable before
    // its native call, so a restart can replay the last action even without its result.
    internal sealed class CnSoloRoundJournal : IDisposable
    {
        private const int MaximumBytes = 16 * 1024 * 1024;
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        private readonly FileStream file;
        private readonly List<JObject> records = new List<JObject>();
        public IReadOnlyList<JObject> Records { get { return records; } }

        public CnSoloRoundJournal(string path, JObject header)
        {
            file = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);
            try
            {
                if (file.Length > MaximumBytes) throw new InvalidDataException("战斗回合记录超出大小限制。");
                var bytes = new byte[(int)file.Length];
                int offset = 0;
                while (offset < bytes.Length)
                {
                    int read = file.Read(bytes, offset, bytes.Length - offset);
                    if (read == 0) throw new EndOfStreamException();
                    offset += read;
                }
                int complete = Array.LastIndexOf(bytes, (byte)'\n') + 1;
                for (int start = 0, end = 0; end < complete; end++)
                {
                    if (bytes[end] != '\n') continue;
                    records.Add(JObject.Parse(Utf8.GetString(bytes, start, end - start),
                        new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error }));
                    start = end + 1;
                }
                if (records.Count != 0 && !JToken.DeepEquals(header, records[0]))
                    throw new InvalidDataException("战斗开场、资源版本或初始结果与本地回合记录不一致。");
                // A torn final line was never committed. Keep every complete record.
                if (complete != file.Length)
                {
                    file.SetLength(complete);
                    file.Flush(true);
                }
                file.Position = complete;
                if (records.Count == 0) Append(header);
            }
            catch
            {
                file.Dispose();
                throw;
            }
        }

        public void Append(JObject record)
        {
            byte[] bytes = Utf8.GetBytes(record.ToString(Formatting.None) + "\n");
            if (file.Length + bytes.Length > MaximumBytes) throw new InvalidDataException("战斗回合记录已满。");
            file.Write(bytes, 0, bytes.Length);
            file.Flush(true);
            records.Add(record);
        }

        public void Dispose() { file.Dispose(); }
    }
}
