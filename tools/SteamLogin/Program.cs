// Local Steam Guard QR pairing only. No credentials in command output.
using System.Text.Json;
using SteamKit2;
using SteamKit2.Authentication;
if (args.Length != 1 || !Directory.Exists(args[0])) return 2;
string cfgDir = args[0];
string tokenPath = Path.Combine(cfgDir, "steam_token.json");
await Login();
return File.Exists(tokenPath) ? 0 : 1;

async Task Login()
{
    string qrPng = Path.Combine(cfgDir, "login_qr.png");
    string? lastUrl = null;
    void SaveAndOpen(string url)
    {
        if (url == lastUrl) return; lastUrl = url;
        var data = new QRCoder.QRCodeGenerator().CreateQrCode(url, QRCoder.QRCodeGenerator.ECCLevel.L);
        File.WriteAllBytes(qrPng, new QRCoder.PngByteQRCode(data).GetGraphic(12));
        try { System.Diagnostics.Process.Start("open", $"\"{qrPng}\""); } catch { }
        Console.WriteLine($"QR refreshed. Scan it in Preview with the Steam app.");
    }

    SteamKit2.Authentication.AuthPollResult? poll = null;
    for (int attempt = 1; attempt <= 6 && poll == null; attempt++)
    {
        // Polling can fail after a CM disconnect. The previous callback pump
        // has stopped by then, so start a fresh connection for each attempt.
        var client = new SteamClient();
        var mgr = new CallbackManager(client);
        var connected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var onConnect = mgr.Subscribe<SteamClient.ConnectedCallback>(_ => connected.TrySetResult());
        using var onDisconnect = mgr.Subscribe<SteamClient.DisconnectedCallback>(_ =>
            connected.TrySetException(new IOException("Steam disconnected")));
        using var stop = new CancellationTokenSource();
        var pump = Task.Run(() =>
        {
            while (!stop.IsCancellationRequested) mgr.RunWaitCallbacks(TimeSpan.FromMilliseconds(100));
        });
        try
        {
            client.Connect();
            await connected.Task.WaitAsync(TimeSpan.FromSeconds(30));
            var qr = await client.Authentication.BeginAuthSessionViaQRAsync(new AuthSessionDetails
            { IsPersistentSession = true, DeviceFriendlyName = "stssync (Mac CLI)" });
            SaveAndOpen(qr.ChallengeURL);
            qr.ChallengeURLChanged = () => SaveAndOpen(qr.ChallengeURL);
            poll = await qr.PollingWaitForResultAsync();
        }
        catch (AuthenticationException ex) when (ex.Result is EResult.AccessDenied or EResult.Cancelled)
        {
            Console.WriteLine("Steam authorization declined");
            break;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[try {attempt}/6] session expired/error ({ex.GetType().Name}), new QR...");
            lastUrl = null;
            await Task.Delay(500);
        }
        finally
        {
            client.Disconnect();
            stop.Cancel();
            await pump;
        }
    }
    if (poll == null) { Console.WriteLine("login failed (retries exhausted)."); return; }
    try { File.Delete(qrPng); } catch { }
    var store = new TokenStore(poll.AccountName, poll.RefreshToken, poll.NewGuardData);
    File.WriteAllText(tokenPath, JsonSerializer.Serialize(store));
    if (!OperatingSystem.IsWindows()) try { File.SetUnixFileMode(tokenPath, UnixFileMode.UserRead | UnixFileMode.UserWrite); } catch { }
    Console.WriteLine("[ok] Steam authorization complete");
}

record TokenStore(string AccountName, string RefreshToken, string? GuardData);
