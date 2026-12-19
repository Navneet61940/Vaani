// LIVE (opt-in): screenshot of a harmless demo window + email through the REAL Outlook (default account) to ONE address the owner named in the run.
// VAANI_LIVE_MAIL_TO=<address>  and  VAANI_REALWINDOW_TESTS=1. The real TurnExecutor + PermissionManager asks the Level-4 card first; the mail is sent only after the yes.
using System.Diagnostics;
using System.Runtime.InteropServices;
using VAANI.Brain.Conversation;
using VAANI.Core.Models;
using VAANI.Tests.Actions;
using VAANI.Wiring;
using VAANI.Wiring.Actions;
using VAANI.Wiring.Mail;
using Xunit;
using Xunit.Abstractions;

namespace VAANI.Tests.Mail;

public class MailLiveOutlookTests(ITestOutputHelper output)
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint FindWindow(string? cls, string title);

    [Fact, Trait("Category", "Live")]
    public async Task Screenshot_of_a_demo_window_is_mailed_through_the_real_outlook_after_the_yes()
    {
        var to = Environment.GetEnvironmentVariable("VAANI_LIVE_MAIL_TO");
        if (string.IsNullOrWhiteSpace(to) || Environment.GetEnvironmentVariable("VAANI_REALWINDOW_TESTS") != "1") { output.WriteLine("LIVE-NOT-RUN: needs VAANI_LIVE_MAIL_TO and VAANI_REALWINDOW_TESTS=1."); return; }
        var dir = Path.Combine(Path.GetTempPath(), "vaani-livemail-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(dir);
        var title = "Vaani Mail Demo " + Guid.NewGuid().ToString("N")[..4];
        var script = "Add-Type -AssemblyName System.Windows.Forms; $f = New-Object System.Windows.Forms.Form; $f.Text = '" + title + "'; $f.StartPosition = 'CenterScreen'; "
            + "$f.Size = New-Object System.Drawing.Size(640,360); $l = New-Object System.Windows.Forms.Label; $l.Text = 'Vaani live mail test: this window is the screenshot'; $l.AutoSize = $true; $l.Font = New-Object System.Drawing.Font('Segoe UI',16); $l.Location = New-Object System.Drawing.Point(30,120); $f.Controls.Add($l); [System.Windows.Forms.Application]::Run($f)";
        using var win = Process.Start(new ProcessStartInfo("powershell.exe", "-NoProfile -WindowStyle Hidden -Command \"" + script + "\"") { UseShellExecute = false, CreateNoWindow = true })!;
        try
        {
            for (var i = 0; i < 100 && FindWindow(null, title) == 0; i++) await Task.Delay(100);
            Assert.NotEqual(0, FindWindow(null, title));
            await Task.Delay(800);

            var port = new OutlookMailPort();
            var quick = port.QuickStatus();
            output.WriteLine($"Outlook quick status: usable={quick.Usable} problem={quick.Problem} {quick.Detail}");
            Assert.True(quick.Usable, "Outlook is not usable: " + quick.Detail);
            var full = await port.StatusAsync(default);
            output.WriteLine($"Outlook account check: usable={full.Usable} problem={full.Problem}");
            Assert.True(full.Usable, full.Detail);

            var (shot, compose, send, _) = MailWiring.Create(Path.Combine(dir, "vaani-data"), port);   // REAL Outlook port + REAL screenshot source
            var exec = new ExecRig(shot, compose, send);
            ConfirmRequest? card = null;
            exec.Exec.ConfirmRequested += c => card = c;
            var o = await exec.Exec.ExecuteAsync(ExecRig.Act("screenshot_save", title, LanguageCode.Hinglish,
                ("then", "send_email"), ("to", to), ("subject", "Vaani live test: screenshot mail"), ("body", "Yeh Vaani ka live test mail hai: ek demo window ka screenshot attached hai.")), "tmail", default);
            output.WriteLine("turn 1 (screenshot + mail asked): confirm=" + o.NeedsConfirmation + " | " + (o.SpokenReply ?? "").Replace("\n", " ").Substring(0, Math.Min(400, (o.SpokenReply ?? "").Length)));
            Assert.True(o.NeedsConfirmation, "the Level-4 send card must come first");
            Assert.Contains(to, (card?.ActionSummary ?? "") + " " + (card?.PlainQuestion ?? "") + " " + (o.SpokenReply ?? ""), StringComparison.OrdinalIgnoreCase);
            var shots = Directory.GetFiles(Path.Combine(dir, "vaani-data"), "*.png", SearchOption.AllDirectories);
            output.WriteLine("screenshot file(s): " + string.Join(", ", shots.Select(f => Path.GetFileName(f) + " " + new FileInfo(f).Length + " bytes")));
            Assert.NotEmpty(shots);

            exec.Confirm.Enqueue(ExecRig.Yes());
            var yes = await exec.Exec.TryResolvePendingAsync("haan", TurnInput.Typed, default);
            output.WriteLine("after the yes: handled=" + yes.Handled + " | " + (yes.Outcome?.SpokenReply ?? "").Replace("\n", " "));
            Assert.True(yes.Handled && yes.Outcome is not null && yes.Outcome.ActFailure is null, "send failed: " + yes.Outcome?.ActFailure);
        }
        finally { try { if (!win.HasExited) win.Kill(true); } catch { } try { Directory.Delete(dir, true); } catch { } }
    }
}
