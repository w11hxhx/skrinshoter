using System;
using System.Collections.Generic;
using System.Drawing;
using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Extensions.Logging.Abstractions;
using SkrinshoterApp;
using SkrinshoterApp.Services.Progress;

internal static class Program
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static async Task Main()
    {
        string folder = Path.Combine(Path.GetTempPath(), "skrinshoter-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            string file = Path.Combine(folder, "image.png");
            File.WriteAllBytes(file, new byte[200000]);
            var operations = new OperationStateService();
            Check(operations.TryStartOperation(OperationType.Screenshot), "First capture was blocked.");
            long first = operations.OperationId;
            operations.StopOperation();
            Check(operations.TryStartOperation(OperationType.Screenshot), "Background upload blocked a new capture.");
            operations.StopOperation(first);
            Check(operations.CurrentOperation == OperationType.Screenshot, "Old upload released a newer capture lock.");
            operations.StopOperation(operations.OperationId);
            Check(operations.CurrentOperation == OperationType.None, "Current capture lock was not released.");
            await ForkUpdateTests.RunAsync();
            await CheckProviders(file);
            await CheckLens(file);
            await CheckCloudStream(file);
            await CheckUploads(file);
            await CheckOcr(folder);
            Console.WriteLine("PASS: concurrent uploads, stable links, partial failures, cancellation, OCR and invalid images.");
        }
        finally { Directory.Delete(folder, true); }
    }

    private static async Task CheckCloudStream(string path)
    {
        var data = new byte[200000];
        new Random(11).NextBytes(data);
        using var cts = new CancellationTokenSource();
        int updates = 0;
        var progress = new SkrinshoterApp.Common.SynchronousProgress<long>(sent =>
        {
            updates++;
            if (updates == 7) cts.Cancel();
        });
        using var content = new ProgressableStreamContent(new MemoryStream(data), progress, 81920, cts.Token);
        for (int i = 0; i < 2; ++i)
        {
            using var output = new MemoryStream();
            await content.CopyToAsync(output);
            Check(System.Linq.Enumerable.SequenceEqual(data, output.ToArray()), "Cloud upload truncated or retry lost data.");
        }
        Check(updates == 6, "Unexpected number of progress updates.");
        using var cancelled = new MemoryStream();
        try { await content.CopyToAsync(cancelled); throw new Exception("Cloud stream ignored cancellation."); }
        catch (OperationCanceledException) { }
        Check(cancelled.Length == 81920, "Cloud stream wrote after cancellation.");

        using var client = new HttpClient(new CloudHandler()) { BaseAddress = new Uri("https://test.invalid") };
        int percent = 0;
        var uploader = new FilePostUploader(client, "userfile", path, new Dictionary<string, string>(),
            "/upload", CancellationToken.None, value => percent = value, _ => Task.CompletedTask);
        await uploader.Upload();
        Check(percent == 100, "Cloud upload failed to reach 100%.");
        using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
        Console.WriteLine("PASS: cloud stream retry, progress, cancellation, multipart and handle cleanup.");
    }

    private sealed class CloudHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            using var body = new MemoryStream();
            await request.Content.CopyToAsync(body);
            Check(body.Length > 200000, "Cloud upload omitted file.");
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }

    private sealed class LensHandler : HttpMessageHandler
    {
        public int Started, Cancelled;
        public bool Fail;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Interlocked.Increment(ref Started);
            string host = request.RequestUri.Host;
            if (Fail || host == "i.nuuls.com") return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            if (host == "img.xyli.eu")
                return new HttpResponseMessage(HttpStatusCode.OK) {
                    Content = new StringContent("{\"link\":\"https://img.xyli.eu/abc?x=1&z=2\"}") };
            if (host == "noikcloud.xyz")
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("invalid") };
            try { await Task.Delay(Timeout.Infinite, token); }
            catch (OperationCanceledException) { Interlocked.Increment(ref Cancelled); throw; }
            throw new Exception("Unreachable");
        }
    }

    private static async Task CheckLens(string file)
    {
        var handler = new LensHandler();
        var sessions = new Sessions();
        var settings = new SettingsManager();
        settings.Settings.CustomUploadProviders.Add(new CustomUploadProvider { Url = "https://custom.invalid/" });
        settings.Settings.CustomUploadProviders.Add(new CustomUploadProvider { Url = "https://disabled.invalid/", Enabled = false });
        var service = new ExternalScreenshotUploadService(new ClientFactory(handler), sessions);
        var cloud = new CloudFileUploadService();
        var coordinator = new ScreenshotUploadCoordinator(cloud, service, new NotificationService(),
            NullLogger<ScreenshotUploadCoordinator>.Instance, settings);
        int opens = 0;
        Uri opened = null;
        Task Open(Uri uri) { opens++; opened = uri; return Task.CompletedTask; }
        await WithTimeout(coordinator.SearchGoogleAsync(file, Open,
            checkImage: (uri, token) => Task.FromResult(uri.Host == "img.xyli.eu")));
        Check(handler.Started == 6 && cloud.Links == "" && handler.Cancelled == 3 && sessions.Disposed == 6,
            "Lens did not start or clean up all enabled providers.");
        Check(opens == 1 && opened.AbsoluteUri == "https://lens.google.com/uploadbyurl?url=https%3A%2F%2Fimg.xyli.eu%2Fraw%2Fabc%3Fx%3D1%26z%3D2",
            "Lens opened the wrong page or lost the image query string.");
        Check(GoogleLensBrowserSearch.DirectImage(new Uri("https://0xl1r.cfd/id")).AbsolutePath == "/raw/id",
            "0xl1r viewer page reached Lens.");
        foreach (var link in new [] { "file:///tmp/x", "http://localhost/x", "http://127.0.0.1/x", "https://user:pw@example.com/x" })
            Check(!GoogleLensBrowserSearch.TryParseLink(link, out _), "Invalid image URI accepted.");
        using (var cancellation = new CancellationTokenSource())
        {
            var wait = coordinator.SearchGoogleAsync(file, Open, cancellation.Token, (uri, token) => Task.FromResult(false));
            cancellation.Cancel();
            try { await WithTimeout(wait); throw new Exception("Cancelled search completed."); }
            catch (OperationCanceledException) { }
        }
        Check(sessions.Disposed == 12 && opens == 1, "Cancelled search leaked a reader or opened Lens.");
        using (File.Open(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
        await WithTimeout(coordinator.SearchGoogleAsync(file, Open, checkImage: (uri, token) => Task.FromResult(true)));
        Check(opens == 2, "Two successful uploads must open exactly one browser tab.");
        handler.Fail = true;
        try
        {
            await WithTimeout(coordinator.SearchGoogleAsync(file, Open, checkImage: (uri, token) => Task.FromResult(false)));
            throw new Exception("No image available but Lens search reported success.");
        }
        catch (InvalidOperationException e) when (e.Message.Contains("No public image")) { }
        Check(opens == 2, "Lens opened on total failure.");
        await WithTimeout(coordinator.SearchGoogleAsync(file, Open, checkImage: (uri, token) => Task.FromResult(true)));
        Check(opens == 3 && opened.AbsoluteUri.Contains("cloud.png"), "Cloud fallback failed.");
        Console.WriteLine("PASS: Lens first valid image, raw links, cloud fallback, cancellation and total failure.");
    }

    private sealed class ProviderHandler : HttpMessageHandler
    {
        public string Endpoint;
        public string Response;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Check(request.RequestUri.AbsoluteUri == Endpoint && request.Method == HttpMethod.Post, "Wrong provider endpoint or method.");
            var form = (MultipartFormDataContent)request.Content;
            var part = System.Linq.Enumerable.Single(form);
            Check(part.Headers.ContentDisposition.Name.Trim('"') == "file" && part.Headers.ContentType.MediaType == "image/png", "Wrong file field.");
            Check((await part.ReadAsByteArrayAsync()).Length == 200000, "Truncated upload.");
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Response) };
        }
    }

    private static async Task CheckProviders(string file)
    {
        var handler = new ProviderHandler();
        var service = new ExternalScreenshotUploadService(new ClientFactory(handler), new Sessions());
        const string url = "https://test.invalid/result.png";
        Check(!ScreenshotUploadDestination.Defaults.HasFlag(ScreenshotUploadDestination.KappaGay), "Kappa should be opt-in.");
        foreach (var item in new[] {
            (ScreenshotUploadDestination.Nuuls, "https://i.nuuls.com/upload", ""),
            (ScreenshotUploadDestination.KappaGay, "https://kappa.gay/api/upload", "link"),
            (ScreenshotUploadDestination.Xyli, "https://img.xyli.eu/upload", "link"),
            (ScreenshotUploadDestination.ZeroXl1r, "https://0xl1r.cfd/upload", "link"),
            (ScreenshotUploadDestination.NoikCloud, "https://noikcloud.xyz/upload", "url")
        })
        {
            handler.Endpoint = item.Item2;
            handler.Response = item.Item3 == "" ? url : "{\"" + item.Item3 + "\":\"" + url + "\"}";
            var result = await service.UploadAsync(item.Item1, file, CancellationToken.None);
            Check(result.Destination == item.Item1 && result.Url == url, "Provider mapping failed: " + item.Item1);
        }
        Console.WriteLine("PASS: built-in multipart provider contracts and opt-in defaults.");
    }

    private static async Task CheckUploads(string file)
    {
        var handler = new GateHandler();
        var sessions = new Sessions();
        var settings = new SettingsManager();
        settings.Settings.CustomUploadProviders.Add(new CustomUploadProvider { Name = "First", Url = "https://test.invalid/first" });
        settings.Settings.CustomUploadProviders.Add(new CustomUploadProvider { Name = "Second", Url = "https://test.invalid/second" });
        var notifications = new NotificationService();
        var cloud = new CloudFileUploadService();
        var service = new ExternalScreenshotUploadService(new ClientFactory(handler), sessions);
        var coordinator = new ScreenshotUploadCoordinator(cloud, service, notifications,
            NullLogger<ScreenshotUploadCoordinator>.Instance, settings);
        var upload = coordinator.UploadAsync(file, "sample", "title", false,
            ScreenshotUploadDestination.Custom | ScreenshotUploadDestination.Skrinshoter);
        await WithTimeout(handler.BothStarted.Task);
        Check(!upload.IsCompleted, "Upload completed before the responses arrived.");
        handler.Second.TrySetResult(true);
        await WithTimeout(handler.SecondFinished.Task);
        Check(!upload.IsCompleted, "Temporary file could be deleted while the first upload is still reading.");
        handler.First.TrySetResult(true);
        var results = await WithTimeout(upload);
        Check(results.Count == 3 && results[0].ServiceName == "First" && results[1].ServiceName == "Second", "Links lost provider order.");
        Check(cloud.Links.Contains("https://test.invalid/first.png") && cloud.Links.Contains("https://test.invalid/second.png"), "Cloud title lost external links.");
        Check(handler.Payloads == 2 && sessions.Disposed == 2, "Upload streams or progress sessions were not finished.");

        handler = new GateHandler { FailFirst = true };
        service = new ExternalScreenshotUploadService(new ClientFactory(handler), sessions);
        coordinator = new ScreenshotUploadCoordinator(cloud, service, notifications, NullLogger<ScreenshotUploadCoordinator>.Instance, settings);
        upload = coordinator.UploadAsync(file, "sample", "", false, ScreenshotUploadDestination.Custom);
        await WithTimeout(handler.BothStarted.Task);
        handler.First.TrySetResult(true);
        handler.Second.TrySetResult(true);
        results = await WithTimeout(upload);
        Check(results.Count == 1 && results[0].ServiceName == "Second" && notifications.Errors == 1, "Partial failure discarded a successful link.");

        handler = new GateHandler { CancelFirst = true };
        service = new ExternalScreenshotUploadService(new ClientFactory(handler), sessions);
        coordinator = new ScreenshotUploadCoordinator(cloud, service, notifications, NullLogger<ScreenshotUploadCoordinator>.Instance, settings);
        upload = coordinator.UploadAsync(file, "sample", "", false, ScreenshotUploadDestination.Custom);
        await WithTimeout(handler.BothStarted.Task);
        handler.First.TrySetResult(true);
        handler.Second.TrySetResult(true);
        results = await WithTimeout(upload);
        Check(results.Count == 1 && results[0].ServiceName == "Second", "Cancelling one service discarded the other link.");

        handler = new GateHandler();
        service = new ExternalScreenshotUploadService(new ClientFactory(handler), sessions);
        coordinator = new ScreenshotUploadCoordinator(cloud, service, notifications, NullLogger<ScreenshotUploadCoordinator>.Instance, settings);
        using (var cancellation = new CancellationTokenSource())
        {
            upload = coordinator.UploadAsync(file, "sample", "", false, ScreenshotUploadDestination.Custom, cancellation.Token);
            await WithTimeout(handler.BothStarted.Task);
            cancellation.Cancel();
            try { await WithTimeout(upload); throw new Exception("Cancellation was ignored."); }
            catch (OperationCanceledException) { }
            Check(handler.Active == 0, "Cancellation returned before all requests stopped.");
        }
        using (File.Open(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
    }

    private static async Task CheckOcr(string folder)
    {
        string file = Path.Combine(folder, "text sample тест.png");
        using (var bitmap = new Bitmap(1000, 220))
        using (var graphics = Graphics.FromImage(bitmap))
        using (var font = new Font("Arial", 32))
        {
            graphics.Clear(Color.White);
            graphics.DrawString("SCREENSHOT 123\nHELLO WORLD", font, Brushes.Black, 20, 20);
            bitmap.Save(file, System.Drawing.Imaging.ImageFormat.Png);
        }
        string text;
        try { text = await WithTimeout(WindowsTextRecognition.RecognizeAsync(file), 65000); }
        catch (InvalidOperationException e) when (e.Message.Contains("Install an OCR language"))
        {
            Console.WriteLine("SKIP: OCR recognition requires a Windows OCR language pack.");
            return;
        }
        Check(text.Contains("123") && text.IndexOf("HELLO", StringComparison.OrdinalIgnoreCase) >= 0 && text.Contains(Environment.NewLine), "OCR lost text, Unicode paths or line breaks: " + text);
        string tall = Path.Combine(folder, "long.png");
        using (var bitmap = new Bitmap(540, 5100))
        using (var graphics = Graphics.FromImage(bitmap))
        using (var font = new Font("Arial", 10))
        {
            graphics.Clear(Color.FromArgb(25, 25, 25));
            graphics.DrawString("SCREENSHOT 123", font, Brushes.White, 15, 20);
            graphics.DrawString("SCREENSHOT 456", font, Brushes.White, 15, 1491);
            graphics.DrawString("SCREENSHOT 789", font, Brushes.White, 15, 5050);
            bitmap.Save(tall, System.Drawing.Imaging.ImageFormat.Png);
        }
        string longText = await WithTimeout(WindowsTextRecognition.RecognizeAsync(tall), 65000);
        Check(longText.Contains("123") && longText.Contains("789") && longText.Contains("456") &&
            longText.IndexOf("456") == longText.LastIndexOf("456"), "Long dark screenshot OCR failed: " + longText);
        // Force the exact preferred-language mismatch that used to stop recognition.
        string script = (string)typeof(WindowsTextRecognition).GetField("Script", BindingFlags.Static | BindingFlags.NonPublic).GetRawConstantValue();
        script = script.Replace("$engine = [Windows.Media.Ocr.OcrEngine]::TryCreateFromUserProfileLanguages()", "$engine = $null");
        var start = new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"WindowsPowerShell\v1.0\powershell.exe"),
            Arguments = "-NoProfile -NonInteractive -EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes(script)),
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        start.EnvironmentVariables["SKR_OCR_IMAGE"] = file;
        using (var process = Process.Start(start))
        {
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(60000)) { process.Kill(); throw new TimeoutException("Fallback OCR timed out."); }
            Check(process.ExitCode == 0, "Installed-language fallback failed: " + await error);
            Check(Encoding.UTF8.GetString(Convert.FromBase64String((await output).Trim())).Contains("123"), "Fallback OCR lost the sample text.");
        }
        using (var cancellation = new CancellationTokenSource())
        {
            cancellation.CancelAfter(10);
            try { await WindowsTextRecognition.RecognizeAsync(file, cancellation.Token); throw new Exception("Running OCR cancellation ignored."); }
            catch (OperationCanceledException) { }
        }
        using (File.Open(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
        using (var bitmap = new Bitmap(200, 100))
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.Clear(Color.White);
            bitmap.Save(file, System.Drawing.Imaging.ImageFormat.Png);
        }
        Check(string.IsNullOrWhiteSpace(await WithTimeout(WindowsTextRecognition.RecognizeAsync(file), 65000)), "Blank image returned text.");
        File.WriteAllText(file, "not an image");
        try { await WithTimeout(WindowsTextRecognition.RecognizeAsync(file), 65000); throw new Exception("Invalid image accepted."); }
        catch (InvalidOperationException) { }
        using (var cancellation = new CancellationTokenSource())
        {
            cancellation.Cancel();
            try { await WindowsTextRecognition.RecognizeAsync(file, cancellation.Token); throw new Exception("OCR cancellation ignored."); }
            catch (OperationCanceledException) { }
        }
        try { await WindowsTextRecognition.RecognizeAsync(Path.Combine(folder, "missing.png")); throw new Exception("Missing image accepted."); }
        catch (FileNotFoundException) { }
    }

    private static async Task WithTimeout(Task task, int milliseconds = 10000)
    {
        if (await Task.WhenAny(task, Task.Delay(milliseconds)) != task) throw new TimeoutException("Test timed out.");
        await task;
    }
    private static async Task<T> WithTimeout<T>(Task<T> task, int milliseconds = 10000)
    {
        await WithTimeout((Task)task, milliseconds);
        return await task;
    }

    private sealed class GateHandler : HttpMessageHandler
    {
        public readonly TaskCompletionSource<bool> BothStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource<bool> First = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource<bool> Second = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource<bool> SecondFinished = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Active, Payloads;
        public bool FailFirst, CancelFirst;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            bool first = request.RequestUri.AbsolutePath == "/first";
            Interlocked.Increment(ref Active);
            try
            {
                using (var output = new MemoryStream())
                {
                    await request.Content.CopyToAsync(output);
                    Check(output.Length > 200000, "Multipart body missing file content.");
                    Interlocked.Increment(ref Payloads);
                }
                if (Payloads == 2) BothStarted.TrySetResult(true);
                using (token.Register(() => (first ? First : Second).TrySetCanceled()))
                    await (first ? First.Task : Second.Task);
                if (first && CancelFirst) throw new OperationCanceledException();
                if (!first) SecondFinished.TrySetResult(true);
                return new HttpResponseMessage(first && FailFirst ? HttpStatusCode.InternalServerError : HttpStatusCode.OK)
                {
                    Content = new StringContent("https://test.invalid/" + (first ? "first" : "second") + ".png")
                };
            }
            finally { Interlocked.Decrement(ref Active); }
        }
    }
    private sealed class ClientFactory : IHttpClientFactory
    {
        private readonly HttpMessageHandler handler;
        public ClientFactory(HttpMessageHandler handler) { this.handler = handler; }
        public HttpClient CreateClient(string name) => new HttpClient(handler, false);
    }
    private sealed class Sessions : IProgressWindowService
    {
        public int Disposed;
        public IProgressSession TryShow(string message, bool showUi, Window owner = null, CancellationToken externalToken = default) => new Session(this, externalToken);
        public IProgressSession TryShow(string message, bool showUi, IntPtr ownerHwnd, CancellationToken externalToken = default) => new Session(this, externalToken);
        private sealed class Session : IProgressSession, IProgress<int>
        {
            private readonly Sessions parent;
            public Session(Sessions parent, CancellationToken token) { this.parent = parent; Token = token; }
            public IProgress<int> Progress => this;
            public CancellationToken Token { get; }
            public void Report(int value) { Check(value >= 0 && value <= 100, "Invalid progress percentage."); }
            public void SetIndeterminate(bool value) { }
            public void UpdateMessage(string message) { }
            public void Dispose() { Interlocked.Increment(ref parent.Disposed); }
        }
    }
}

// Infrastructure doubles: the coordinator, HTTP multipart uploader, stream and OCR are production sources.
namespace SkrinshoterApp
{
    public sealed class SettingsManager { public Settings Settings { get; } = new Settings(); public void SaveSettings() { } }
    public sealed class Settings { public bool CheckForUpdates { get; set; } = true; public string SkippedForkUpdateVersion { get; set; } = ""; public List<CustomUploadProvider> CustomUploadProviders { get; } = new List<CustomUploadProvider>(); }
    public sealed class NotificationService { public int Errors; public void ShowError(string text) { Errors++; } }
    public class LocalizableObservableObject : CommunityToolkit.Mvvm.ComponentModel.ObservableObject { }
    public sealed class AppInfoProvider { public Version Version => new Version("4.87.4.7"); }
    public sealed class AppShutdownService { public int Calls; public Task ShutdownAsync() { Calls++; return Task.CompletedTask; } }
    public enum CloudFileUploadType { Screenshot }
    public sealed class CloudFileUploadService
    {
        public string Links;
        public Task<string> UploadSearchImageAsync(string path, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Links = "";
            return Task.FromResult("https://test.invalid/cloud.png");
        }
        public Task<string> UploadFile(string path, CloudFileUploadType type, string name, string extension, string title,
            bool scrolling, bool copyLinkToClipboard) { Links = title; return Task.FromResult("https://test.invalid/cloud.png"); }
    }
    public static class HttpClientConfig { public static class Names { public const string ExternalScreenshotUpload = "test"; public const string AppUpdateChecker = "updates"; public const string ForkUpdateDownload = "download"; } }
}
namespace System.Net.Http
{
    public interface IHttpClientFactory { HttpClient CreateClient(string name); }
}
