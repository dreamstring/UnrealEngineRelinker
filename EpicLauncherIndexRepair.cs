using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using static System.IO.Path;

record EngineInstallation(string Version, string Folder, string Status, JsonObject? Entry = null);
static class EpicLauncherIndexRepair
{
    public static string Data => Registry.GetValue(@"HKEY_CURRENT_USER\Software\Epic Games\EpicGamesLauncher", "AppDataPath", null) as string ?? Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "com.epicgames.eglv2");
    public static string Index => Combine(Data, "installations.jsonl");
    public static bool Running => Process.GetProcessesByName("EpicGamesLauncher").Length != 0;
    static readonly string[] catalogItemIds = "d33c86e1279b45fc9a889f5e64ed6705 971660b9efb0475f929ccd9770061fe9 0eac53dcfe8748598f1dbded4daa624a aa3bb95475084190ac97c8cab3c79ab1 5e7c497460f64ae19e6c3aaef8b421cc 1b3c549b6a724e90ad94d9c1f410bc96 73923380f4d944d5bcb6d77a0640d26d 7299c1cd206b4bb58658a98199b66860 18b3b415bc434c5b974f50488360ca31 bcb2c746e050475bb0a0363aa5a8dff9".Split();
    const string Exe = "Engine/Binaries/Win64/UnrealEditor.exe";
    static void Require(bool ok, string msg = "清单格式不支持")
    {
        if (!ok)
            throw new InvalidDataException(msg);
    }
    static string GetStringField(JsonNode n, string k) => n[k]?.ToString() ?? "";
    static string ReadManifestString(BinaryReader r)
    {
        int n = r.ReadInt32();
        Require(n is >= -32768 and <= 32768);
        return (n < 0 ? Encoding.Unicode : Encoding.UTF8).GetString(r.ReadBytes(n < 0 ? -2 * n : n)).TrimEnd('\0');
    }
    static JsonObject? ReadEngineManifest(string path, string dir, string app, string version, int minor)
    {
        string id = GetFileNameWithoutExtension(path).ToUpperInvariant();
        if (!Guid.TryParseExact(id, "N", out _))
            return null;
        using var f = File.OpenRead(path);
        using var h = new BinaryReader(f);
        Require(h.ReadUInt32() == 0x44BEC00C);
        int offset = h.ReadInt32(), len = h.ReadInt32();
        h.ReadInt32();
        var hash = h.ReadBytes(20);
        int flag = h.ReadByte();
        Require(len > 0 && len < 300000000 && flag <= 1);
        f.Position = offset;
        var bytes = new byte[len];
        if (flag == 1)
        {
            using var z = new ZLibStream(f, CompressionMode.Decompress, true);
            z.ReadExactly(bytes);
        }
        else
            f.ReadExactly(bytes);
        Require(SHA1.HashData(bytes).SequenceEqual(hash), "清单校验失败");
        using var m = new MemoryStream(bytes);
        using var r = new BinaryReader(m);
        int meta = r.ReadInt32();
        m.Position = 14;
        if (ReadManifestString(r) != app)
            return null;
        var build = ReadManifestString(r);
        if (!build.StartsWith(version + "-", StringComparison.Ordinal) || !build.EndsWith("-Windows") || ReadManifestString(r) != Exe || ReadManifestString(r) != "")
            return null;
        m.Position = meta;
        long chunk = m.Position;
        m.Position = chunk + r.ReadUInt32() + 5;
        int count = r.ReadInt32();
        Require(count > 0 && count < 1200000);
        var names = new string[count];
        for (int j = 0; j < count; j++)
            names[j] = ReadManifestString(r);
        for (int j = 0; j < count; j++)
            ReadManifestString(r);
        int start = (int)m.Position;
        foreach (string key in new[] { Exe, "Engine/Build/Build.version", "Engine/Build/InstalledBuild.txt" })
        {
            int i = Array.IndexOf(names, key);
            if (i < 0)
                return null;
            using var actual = File.Open(Combine(dir, key), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (!SHA1.HashData(actual).AsSpan().SequenceEqual(bytes.AsSpan(start + i * 20, 20)))
                return null;
        }
        m.Position = start + 21L * count;
        var samples = new Dictionary<string, List<string>>();
        for (int j = 0; j < count; j++)
        {
            var tags = r.ReadInt32();
            Require(tags is >= 0 and < 1000);
            for (int k = 0; k < tags; k++)
            {
                string t = ReadManifestString(r);
                if (tags != 1 || t.Length == 0)
                    continue;
                if (!samples.TryGetValue(t, out var list))
                    samples[t] = list = new();
                list.Add(names[j]);
            }
        }
        var installed = new JsonArray("");
        foreach (var (tag, files) in samples)
        {
            int hits = 0, n = Math.Min(files.Count, 13);
            for (int i = 0; i < n; i++)
            {
                string rel = files[i * files.Count / n];
                Require(!IsPathRooted(rel) && !rel.Contains("..") && !rel.Contains(':'));
                if (File.Exists(Combine(dir, rel)))
                    hits++;
            }
            if (hits > n / 2)
                installed.Add(tag);
        }
        string item = minor >= 0 && minor < catalogItemIds.Length ? catalogItemIds[minor] : "";
        var companion = ChangeExtension(path, ".mancpn");
        if (File.Exists(companion))
        {
            var c = JsonNode.Parse(File.ReadAllText(companion))!;
            Require(GetStringField(c, "AppName") == app && GetStringField(c, "CatalogNamespace") == "ue" && (item == "" || item == GetStringField(c, "CatalogItemId")), "商品编号冲突");
            item = GetStringField(c, "CatalogItemId");
        }
        Require(Guid.TryParseExact(item, "N", out _), "缺少商品编号");
        return new JsonObject { ["installationId"] = id, ["complete"] = true, ["dir"] = dir, ["platform"] = "Windows", ["namespace"] = "ue", ["itemId"] = item, ["artifactId"] = app, ["version"] = build, ["tags"] = installed, ["sidecar"] = new JsonObject { ["revision"] = 0 }, ["launchCommand"] = "", ["launchExecutable"] = Exe };
    }
    public static Dictionary<string, JsonObject> ReadInstallationIndex(byte[] raw)
    {
        var lines = new UTF8Encoding(false, true).GetString(raw).TrimStart('\uFEFF').Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Require(lines.Length > 0 && JsonNode.Parse(lines[0])?["version"]?.GetValue<int>() == 1, "不支持此索引版本");
        var map = new Dictionary<string, JsonObject>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines.Skip(1))
        {
            var x = JsonNode.Parse(line)!.AsObject();
            var id = GetStringField(x, "installationId");
            Require(id != "", "索引存在无编号记录");
            if (x["deleted"]?.GetValue<bool>() == true)
                map.Remove(id);
            else
                map[id] = x;
        }
        return map;
    }
    public static List<EngineInstallation> ScanInstallations(string root, byte[] raw)
    {
        var map = ReadInstallationIndex(raw);
        var rows = new List<EngineInstallation>();
        var pending = new Stack<string>();
        pending.Push(TrimEndingDirectorySeparator(GetFullPath(root)));
        while (pending.TryPop(out var dir))
        {
            var v = GetFileName(dir);
            try
            {
                if (!File.Exists(Combine(dir, "Engine/Build/Build.version")) && !(v.StartsWith("UE_", StringComparison.OrdinalIgnoreCase) && Directory.Exists(Combine(dir, "Engine"))))
                {
                    foreach (var sub in Directory.EnumerateDirectories(dir, "*", new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true }))
                        pending.Push(sub);
                    continue;
                }
                var bv = Combine(dir, "Engine/Build/Build.version");
                if (!File.Exists(bv) || !File.Exists(Combine(dir, Exe)) || !File.Exists(Combine(dir, "Engine/Binaries/Win64/UnrealEditor-Core.dll")))
                {
                    if (v.StartsWith("UE_"))
                        rows.Add(new(v, dir, "文件不完整"));
                    continue;
                }
                using var input = File.Open(bv, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                var b = JsonNode.Parse(input)!;
                int minor = b["MinorVersion"]!.GetValue<int>();
                v = $"{b["MajorVersion"]}.{minor}.{b["PatchVersion"]}";
                Require(GetStringField(b, "MajorVersion") == "5", "只支持 UE5");
                string app = "UE_5." + minor;
                var existing = map.Values.FirstOrDefault(x => GetStringField(x, "artifactId") == app);
                if (existing != null)
                {
                    var same = string.Equals(TrimEndingDirectorySeparator(GetFullPath(GetStringField(existing, "dir"))), dir, StringComparison.OrdinalIgnoreCase);
                    if (!same || existing["complete"]?.GetValue<bool>() != true || File.Exists(Combine(dir, ".egstore", GetStringField(existing, "installationId") + ".manifest")))
                    {
                        rows.Add(new(v, dir, !same ? "已登记其他路径" : existing["complete"]?.GetValue<bool>() == true ? "已登记" : "安装未完成"));
                        continue;
                    }
                }
                Require(Directory.Exists(Combine(dir, ".egstore")), "缺少 .egstore");
                var matches = new List<JsonObject>();
                foreach (var p in Directory.GetFiles(Combine(dir, ".egstore"), "*.manifest").OrderByDescending(File.GetLastWriteTimeUtc))
                {
                    var e = ReadEngineManifest(p, dir, app, v, minor);
                    if (e != null)
                        matches.Add(e);
                }
                Require(matches.Count > 0, "无匹配的安装清单");
                var entry = matches[0];
                Require(matches.All(x => GetStringField(x, "version") == GetStringField(entry, "version")), "多份清单冲突");
                Require(existing == null && !map.ContainsKey(GetStringField(entry, "installationId")), "原登记异常，需人工核对");
                rows.Add(new(v, dir, "可修复", entry));
            }
            catch (Exception ex) { rows.Add(new(v, dir, ex.Message)); }
        }
        foreach (var g in rows.Where(x => x.Entry != null).GroupBy(x => GetStringField(x.Entry!, "artifactId")).Where(g => g.Count() > 1).ToList())
            foreach (var row in g)
                rows[rows.IndexOf(row)] = row with
                {
                    Status = "重复版本，请单独扫描",
                    Entry = null
                };
        return rows.OrderByDescending(x => x.Version).ToList();
    }
    public static string RepairInstallationIndex(string file, byte[] before, List<EngineInstallation> selected)
    {
        Require(selected.Count > 0, "未选择版本");
        var map = ReadInstallationIndex(before);
        string suffix = before.Last() == '\n' ? "" : "\n";
        foreach (var row in selected)
        {
            var e = row.Entry!.DeepClone();
            e["writtenAt"] = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ");
            Require(!map.Values.Any(x => GetStringField(x, "artifactId") == GetStringField(e, "artifactId")) && map.TryAdd(GetStringField(e, "installationId"), e.AsObject()), "存在重复记录");
            suffix += e.ToJsonString() + "\n";
        }
        var result = before.Concat(Encoding.UTF8.GetBytes(suffix)).ToArray();
        Require(ReadInstallationIndex(result).Count == map.Count, "写前校验失败");
        string temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp", backup = file + "." + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + ".bak";
        try
        {
            using (var s = new FileStream(temp, FileMode.CreateNew))
            {
                s.Write(result);
                s.Flush(true);
            }
            Require((file != Index || !Running) && File.ReadAllBytes(file).SequenceEqual(before), "Epic 正在运行或索引已变化，请退出并重扫");
            File.Replace(temp, file, backup);
            Require(File.ReadAllBytes(file).SequenceEqual(result), "写后校验失败，备份位于 " + backup);
            return backup;
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
