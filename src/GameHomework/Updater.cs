using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using GameHomework.Core;

namespace GameHomework
{
    /// <summary>
    /// 자동 업데이트: GitHub 최신 릴리즈를 확인 → exe를 받아 해시 확인 → 실행 중인 exe와 바꿔치기 → 새 버전으로 다시 시작.
    /// (실행 중인 exe는 지울 수 없지만 이름은 바꿀 수 있어서, 지금 exe를 .old.exe로 바꾸고 그 자리에 새 exe를 둔다)
    /// </summary>
    public static class Updater
    {
        private const string LatestApi = "https://api.github.com/repos/kjs950107/GameSchedule/releases/latest";
        public const string ReleasesPage = "https://github.com/kjs950107/GameSchedule/releases/latest";

        /// <summary>처음 확인은 켜고 조금 뒤, 그 다음은 6시간마다</summary>
        private static readonly TimeSpan FirstDelay = TimeSpan.FromSeconds(30);
        private static readonly TimeSpan Interval = TimeSpan.FromHours(6);

        private static readonly HttpClient Http = CreateClient();
        private static DispatcherTimer? _timer;
        private static bool _busy;
        /// <summary>"알려만 주기"에서 이번 실행 중 이미 알린 버전 (같은 버전을 6시간마다 또 알리지 않게)</summary>
        private static Version? _notified;

        private static HttpClient CreateClient()
        {
            var c = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
            c.DefaultRequestHeaders.UserAgent.ParseAdd("GameHomework-Updater");
            return c;
        }

        public static Version Current => UpdateCore.ParseVersion(App.Version) ?? new Version(0, 0, 0);

        /// <summary>
        /// 바꿔치기할 exe 경로. 개발 중(dotnet run 등)이면 null → 업데이트 안 함
        /// </summary>
        public static string? ExePath
        {
            get
            {
                var p = Environment.ProcessPath;
                if (string.IsNullOrEmpty(p) || !p.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return null;
                if (Path.GetFileNameWithoutExtension(p).Equals("dotnet", StringComparison.OrdinalIgnoreCase)) return null;
                return p;
            }
        }

        private static string OldPath(string exe) => Path.Combine(Path.GetDirectoryName(exe)!, Path.GetFileNameWithoutExtension(exe) + ".old.exe");
        private static string NewPath(string exe) => exe + ".new";

        /// <summary>앱 시작 때: 지난 업데이트에서 남은 파일 정리 + 자동 확인 시작</summary>
        public static void Start()
        {
            CleanupLeftovers();
            _timer = new DispatcherTimer { Interval = FirstDelay };
            _timer.Tick += async (s, e) =>
            {
                _timer.Interval = Interval;
                await AutoCheckAsync();
            };
            _timer.Start();
        }

        public static void CleanupLeftovers()
        {
            var exe = ExePath;
            if (exe == null) return;
            foreach (var f in new[] { OldPath(exe), NewPath(exe) })
            {
                try { if (File.Exists(f)) File.Delete(f); } catch { /* 아직 안 끝난 옛 프로세스 → 다음에 */ }
            }
        }

        public static async Task<ReleaseInfo?> CheckAsync()
        {
            var json = await Http.GetStringAsync(LatestApi);
            return UpdateCore.ParseLatest(json);
        }

        /// <summary>6시간마다: 설정에 따라 자동 교체 / 알림 / 아무것도 안 함</summary>
        private static async Task AutoCheckAsync()
        {
            var mode = AppState.Data.UpdateMode;
            if (mode == UpdateMode.Off || _busy || ExePath == null) return;
            ReleaseInfo? r;
            try { r = await CheckAsync(); }
            catch { return; } // 인터넷이 안 되면 조용히 다음에
            if (!UpdateCore.ShouldUpdate(r, Current)) return;

            if (mode == UpdateMode.Auto)
            {
                App.ShowTrayMessage("업데이트", $"새 버전 v{r!.Version.ToString(3)}을(를) 받는 중이에요. 끝나면 자동으로 다시 켜져요.");
                var err = await InstallAsync(r);
                if (err != null)
                    App.ShowTrayMessage("업데이트 실패", err + "\n이 알림을 누르면 다운로드 페이지가 열려요.", () => OpenUrl(r.PageUrl));
            }
            else if (_notified == null || UpdateCore.IsNewer(r!.Version, _notified))
            {
                _notified = r!.Version;
                App.ShowTrayMessage("새 버전이 있어요",
                    $"v{r.Version.ToString(3)} (지금 v{App.Version}) — 이 알림을 누르면 업데이트해요.",
                    () => _ = ConfirmAndInstallAsync(r, null));
            }
        }

        /// <summary>설정의 [지금 확인] / 트레이 메뉴</summary>
        public static async Task CheckNowAsync(Window? owner)
        {
            if (_busy) return;
            if (ExePath == null)
            {
                Show(owner, "개발용 실행(dotnet run 등)에서는 업데이트할 수 없어요.", MessageBoxImage.Information);
                return;
            }
            ReleaseInfo? r;
            try { r = await CheckAsync(); }
            catch (Exception ex)
            {
                Show(owner, "업데이트를 확인하지 못했어요. 인터넷 연결을 확인해 주세요.\n\n" + ex.Message, MessageBoxImage.Warning);
                return;
            }
            if (r == null || !UpdateCore.IsNewer(r.Version, Current))
            {
                Show(owner, $"최신 버전이에요. (v{App.Version})", MessageBoxImage.Information);
                return;
            }
            if (r.ExeUrl == null)
            {
                Show(owner, $"v{r.Version.ToString(3)}이(가) 나왔지만 아직 exe 파일이 올라오지 않았어요. 몇 분 뒤에 다시 확인해 주세요.", MessageBoxImage.Information);
                return;
            }
            await ConfirmAndInstallAsync(r, owner);
        }

        private static async Task ConfirmAndInstallAsync(ReleaseInfo r, Window? owner)
        {
            var msg = $"새 버전 v{r.Version.ToString(3)}이(가) 있어요. (지금 v{App.Version})\n\n지금 업데이트할까요? 받는 동안 잠깐 걸리고, 끝나면 자동으로 다시 켜져요. 데이터는 그대로예요.";
            var ok = owner != null
                ? MessageBox.Show(owner, msg, "업데이트", MessageBoxButton.YesNo, MessageBoxImage.Question)
                : MessageBox.Show(msg, "업데이트", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (ok != MessageBoxResult.Yes) return;
            var err = await InstallAsync(r);
            if (err != null)
            {
                if (MessageBox.Show(err + "\n\n다운로드 페이지를 열까요? (직접 받아서 바꿔도 돼요)", "업데이트 실패",
                        MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
                    OpenUrl(r.PageUrl);
            }
        }

        /// <summary>받기 → 해시 확인 → 바꿔치기 → 다시 시작. 실패하면 오류 문구 (성공하면 앱이 꺼지므로 돌아오지 않음)</summary>
        public static async Task<string?> InstallAsync(ReleaseInfo r)
        {
            var exe = ExePath;
            if (exe == null) return "개발용 실행에서는 업데이트할 수 없어요.";
            if (r.ExeUrl == null) return "릴리즈에 exe 파일이 없어요.";
            if (_busy) return null;
            _busy = true;
            string newPath = NewPath(exe), oldPath = OldPath(exe);
            try
            {
                // 1) 같은 폴더에 받기 (같은 드라이브여야 이름 바꾸기가 확실)
                try
                {
                    using var resp = await Http.GetAsync(r.ExeUrl, HttpCompletionOption.ResponseHeadersRead);
                    resp.EnsureSuccessStatusCode();
                    await using var fs = File.Create(newPath);
                    await resp.Content.CopyToAsync(fs);
                }
                catch (UnauthorizedAccessException)
                {
                    return $"프로그램 폴더에 파일을 쓸 수 없어요 ({Path.GetDirectoryName(exe)}).\n'Program Files' 같은 곳이면 문서·바탕화면 아래 폴더로 옮겨 두면 자동 업데이트가 돼요.";
                }

                // 2) 해시 확인 (릴리즈에 .sha256이 있으면)
                if (r.HashUrl != null)
                {
                    var expected = UpdateCore.ParseSha256(await Http.GetStringAsync(r.HashUrl));
                    string actual;
                    await using (var fs = File.OpenRead(newPath))
                        actual = Convert.ToHexString(await SHA256.HashDataAsync(fs)).ToLowerInvariant();
                    if (expected != null && expected != actual)
                    {
                        TryDelete(newPath);
                        return "받은 파일이 릴리즈의 해시와 달라요. 안전을 위해 업데이트를 멈췄어요.";
                    }
                }

                // 3) 바꿔치기: 지금 exe → .old.exe, 새 exe → 원래 이름
                TryDelete(oldPath);
                File.Move(exe, oldPath);
                try { File.Move(newPath, exe); }
                catch
                {
                    File.Move(oldPath, exe); // 되돌리기
                    throw;
                }

                // 4) 새 버전 실행 → 나는 종료 (새 버전은 내가 끝날 때까지 기다렸다가 시작)
                Process.Start(new ProcessStartInfo(exe, $"--updated {App.Version}")
                {
                    UseShellExecute = false,
                    WorkingDirectory = Path.GetDirectoryName(exe)!
                });
                App.ExitApp();
                return null;
            }
            catch (Exception ex)
            {
                TryDelete(newPath);
                App.LogError("업데이트", ex);
                return "업데이트하지 못했어요: " + ex.Message;
            }
            finally
            {
                _busy = false;
            }
        }

        private static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }

        public static void OpenUrl(string url)
        {
            try { Process.Start(new ProcessStartInfo(string.IsNullOrEmpty(url) ? ReleasesPage : url) { UseShellExecute = true }); }
            catch { }
        }

        private static void Show(Window? owner, string text, MessageBoxImage icon)
        {
            if (owner != null) MessageBox.Show(owner, text, "업데이트", MessageBoxButton.OK, icon);
            else MessageBox.Show(text, "업데이트", MessageBoxButton.OK, icon);
        }
    }
}
