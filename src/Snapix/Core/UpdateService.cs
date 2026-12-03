using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace Snapix.Core
{
    /// <summary>
    /// Checks GitHub Releases for a newer Snapix, downloads the installer and runs it silently.
    /// The installer closes Snapix, updates it, and starts it again.
    /// </summary>
    public sealed class UpdateService
    {
        private const string LatestReleaseApi = "https://api.github.com/repos/JeanPhi08/snapix/releases/latest";

        private readonly App _app;
        private readonly DispatcherTimer _timer;
        private bool _busy;
        private string _pendingInstaller;
        private Version _pendingVersion;

        public static Version CurrentVersion
        {
            get
            {
                var v = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(1, 0, 0);
                return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
            }
        }

        public UpdateService(App app)
        {
            _app = app;
            _timer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
            _timer.Tick += OnTick;
        }

        private DateTime _nextCheck = DateTime.Now.AddMinutes(2); // first check shortly after startup

        public void Start() => _timer.Start();

        private async void OnTick(object sender, EventArgs e)
        {
            if (_pendingInstaller != null)
            {
                TryInstallPending();
                return;
            }
            if (!AppSettings.Current.AutoUpdate || DateTime.Now < _nextCheck) return;
            _nextCheck = DateTime.Now.AddHours(1);
            await CheckAsync(manual: false);
        }

        public async Task CheckAsync(bool manual)
        {
            if (_busy) return;
            _busy = true;
            try
            {
                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
                http.DefaultRequestHeaders.UserAgent.ParseAdd("Snapix-Updater");
                http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");

                using var resp = await http.GetAsync(LatestReleaseApi);
                if (!resp.IsSuccessStatusCode)
                {
                    if (manual) Info("Impossible de vérifier les mises à jour pour le moment.\n(Code " + (int)resp.StatusCode + ")");
                    return;
                }
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                var root = doc.RootElement;
                var tag = root.GetProperty("tag_name").GetString() ?? "";
                if (!Version.TryParse(tag.TrimStart('v', 'V'), out var latest)) return;
                latest = new Version(latest.Major, latest.Minor, Math.Max(0, latest.Build));

                if (latest <= CurrentVersion)
                {
                    if (manual) Info($"Snapix est à jour (version {CurrentVersion}).");
                    return;
                }

                string url = null, name = null;
                foreach (var asset in root.GetProperty("assets").EnumerateArray())
                {
                    var n = asset.GetProperty("name").GetString() ?? "";
                    if (n.StartsWith("Snapix-Setup-", StringComparison.OrdinalIgnoreCase) && n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    {
                        url = asset.GetProperty("browser_download_url").GetString();
                        name = n;
                        break;
                    }
                }
                if (url == null || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != "https" || !uri.Host.EndsWith("github.com", StringComparison.OrdinalIgnoreCase))
                {
                    if (manual) Info("La nouvelle version n'a pas d'installateur téléchargeable.");
                    return;
                }

                var dir = Path.Combine(Path.GetTempPath(), "SnapixUpdate");
                Directory.CreateDirectory(dir);
                var file = Path.Combine(dir, name);
                using (var dl = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead))
                {
                    dl.EnsureSuccessStatusCode();
                    await using var fs = new FileStream(file + ".part", FileMode.Create, FileAccess.Write);
                    await dl.Content.CopyToAsync(fs);
                }
                if (File.Exists(file)) File.Delete(file);
                File.Move(file + ".part", file);

                _pendingInstaller = file;
                _pendingVersion = latest;
                if (manual)
                {
                    var r = MessageBox.Show($"La version {latest} de Snapix est prête.\nL'installer maintenant ? Snapix redémarrera tout seul.",
                        "Snapix — mise à jour", MessageBoxButton.YesNo, MessageBoxImage.Question);
                    if (r == MessageBoxResult.Yes) Install();
                }
                else
                {
                    TryInstallPending();
                }
            }
            catch (Exception ex)
            {
                App.LogError(ex);
                if (manual) Info("Erreur lors de la vérification des mises à jour :\n" + ex.Message);
            }
            finally
            {
                _busy = false;
            }
        }

        /// <summary>Installs silently, but only when no Snapix window is open (never interrupt an edit).</summary>
        private void TryInstallPending()
        {
            if (_pendingInstaller == null) return;
            if (Application.Current.Windows.Cast<Window>().Any(w => w.IsVisible)) return;
            Install();
        }

        private void Install()
        {
            var file = _pendingInstaller;
            if (file == null || !File.Exists(file)) { _pendingInstaller = null; return; }
            try
            {
                _app.Notify("Mise à jour de Snapix", $"Installation de la version {_pendingVersion}…");
                HistoryStore.Instance.Flush();
                AppSettings.Save();
                Process.Start(new ProcessStartInfo(file, "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP-") { UseShellExecute = true });
                _pendingInstaller = null;
                // The installer closes Snapix and starts the new version.
            }
            catch (Exception ex)
            {
                App.LogError(ex);
                _pendingInstaller = null;
            }
        }

        private static void Info(string text) => MessageBox.Show(text, "Snapix — mise à jour", MessageBoxButton.OK, MessageBoxImage.Information);
    }
}
