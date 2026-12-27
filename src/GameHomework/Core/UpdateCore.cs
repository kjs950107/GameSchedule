using System;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace GameHomework.Core
{
    /// <summary>GitHub 최신 릴리즈 정보</summary>
    public sealed class ReleaseInfo
    {
        public Version Version { get; init; } = new(0, 0, 0);
        public string Tag { get; init; } = "";
        /// <summary>GameHomework.exe 받는 주소 (없으면 null)</summary>
        public string? ExeUrl { get; init; }
        /// <summary>GameHomework.exe.sha256 받는 주소 (없으면 null)</summary>
        public string? HashUrl { get; init; }
        public string PageUrl { get; init; } = "";
        public string Notes { get; init; } = "";
    }

    /// <summary>자동 업데이트에서 네트워크·파일과 상관없는 부분 (테스트 가능)</summary>
    public static class UpdateCore
    {
        public const string ExeAssetName = "GameHomework.exe";

        /// <summary>"v1.13.0" / "1.13" → 1.13.0. 못 읽으면 null</summary>
        public static Version? ParseVersion(string? tag)
        {
            var m = Regex.Match(tag ?? "", @"(\d+)\.(\d+)(?:\.(\d+))?");
            if (!m.Success) return null;
            return new Version(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value),
                m.Groups[3].Success ? int.Parse(m.Groups[3].Value) : 0);
        }

        /// <summary>앞 3자리(주.부.수정)만 비교</summary>
        public static bool IsNewer(Version latest, Version current) =>
            Norm(latest).CompareTo(Norm(current)) > 0;

        private static Version Norm(Version v) => new(v.Major, v.Minor, Math.Max(0, v.Build));

        /// <summary>GitHub API releases/latest 응답 읽기. 형식이 이상하면 null</summary>
        public static ReleaseInfo? ParseLatest(string json)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object) return null;
                if (root.TryGetProperty("draft", out var d) && d.ValueKind == JsonValueKind.True) return null;
                if (root.TryGetProperty("prerelease", out var p) && p.ValueKind == JsonValueKind.True) return null;
                string tag = root.TryGetProperty("tag_name", out var t) ? t.GetString() ?? "" : "";
                var ver = ParseVersion(tag);
                if (ver == null) return null;
                string? exe = null, hash = null;
                if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
                {
                    foreach (var a in assets.EnumerateArray())
                    {
                        var name = a.TryGetProperty("name", out var n) ? n.GetString() : null;
                        var url = a.TryGetProperty("browser_download_url", out var u) ? u.GetString() : null;
                        if (string.Equals(name, ExeAssetName, StringComparison.OrdinalIgnoreCase)) exe = url;
                        else if (string.Equals(name, ExeAssetName + ".sha256", StringComparison.OrdinalIgnoreCase)) hash = url;
                    }
                }
                return new ReleaseInfo
                {
                    Version = ver,
                    Tag = tag,
                    ExeUrl = exe,
                    HashUrl = hash,
                    PageUrl = root.TryGetProperty("html_url", out var h) ? h.GetString() ?? "" : "",
                    Notes = root.TryGetProperty("body", out var b) ? b.GetString() ?? "" : ""
                };
            }
            catch (JsonException)
            {
                return null;
            }
        }

        /// <summary>".sha256" 파일 내용에서 해시 64자리 (소문자). 없으면 null</summary>
        public static string? ParseSha256(string? text)
        {
            var m = Regex.Match(text ?? "", @"\b[0-9a-fA-F]{64}\b");
            return m.Success ? m.Value.ToLowerInvariant() : null;
        }

        /// <summary>업데이트할 대상인지: 새 버전이고, exe 파일이 붙어 있어야 함</summary>
        public static bool ShouldUpdate(ReleaseInfo? r, Version current) =>
            r != null && r.ExeUrl != null && IsNewer(r.Version, current);
    }
}
