// Owner 2026-12-15 ("take a screenshot and attach it in an email"): the MAIL PORT. Handlers (compose_email / send_email) talk only to IMailPort, so unit
// tests never touch the real Outlook. The real port is the installed classic Outlook through COM ("Outlook.Application"), driven by late binding on a
// dedicated STA thread: no window is shown except the draft compose_email asks to show (MailItem.Display), sending uses Outlook's DEFAULT account.
// Before COM is touched the registry is checked (QuickStatus): no Outlook, no mail profile, or "always ask which profile" = Outlook would open a setup /
// profile dialog in front of the person, so nothing is started and the reason is said instead.
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace VAANI.Wiring.Mail;

public enum MailProblem { None, NotInstalled, NoProfile, AsksForProfile, NoAccount, Failed }

/// <summary>The account Outlook sends from (display name + address; never a password).</summary>
public sealed record MailAccountInfo(string DisplayName, string Address);

/// <summary>Whether mail can be used now. <see cref="Detail"/> = the reason in plain English when not.</summary>
public sealed record MailStatus(MailProblem Problem, string? Detail, MailAccountInfo? Account = null)
{
    public bool Usable => Problem == MailProblem.None;
    public static MailStatus Fine(MailAccountInfo? account = null) => new(MailProblem.None, null, account);
}

/// <summary>One recipient as said (a name or an address): the address chosen, or the candidates / the reason.</summary>
public sealed record MailResolution(string Said, string? Address, string? Name, IReadOnlyList<string> Candidates, string? Problem)
{
    public bool Ok => Address is { Length: > 0 };
}

/// <summary>The exact mail (addresses already resolved; attachment paths are full paths).</summary>
public sealed record MailMessage(IReadOnlyList<string> To, IReadOnlyList<string> Cc, string Subject, string Body, IReadOnlyList<string> Attachments);

public sealed record MailDraftResult(bool Ok, string? Error, string? DraftId);

public sealed record MailSendResult(bool Ok, string? Error, string? From);

public interface IMailPort
{
    /// <summary>Registry only: never starts Outlook (cheap; used before anything else).</summary>
    MailStatus QuickStatus();
    /// <summary>Starts / attaches to Outlook in the background and reads the default sending account.</summary>
    Task<MailStatus> StatusAsync(CancellationToken ct);
    /// <summary>A name through Outlook's address book (contacts / directory).</summary>
    Task<MailResolution> ResolveAsync(string nameOrAddress, CancellationToken ct);
    /// <summary>Saves the mail as a DRAFT (nothing is sent); <paramref name="show"/> opens it in front for the person.</summary>
    Task<MailDraftResult> CreateDraftAsync(MailMessage message, bool show, CancellationToken ct);
    /// <summary>Sends through Outlook's default account.</summary>
    Task<MailSendResult> SendAsync(MailMessage message, CancellationToken ct);
    /// <summary>Deletes a draft this port created (live test clean-up).</summary>
    Task<bool> DeleteDraftAsync(string draftId, CancellationToken ct);
}

public static partial class MailAddress
{
    [GeneratedRegex(@"^[A-Za-z0-9.!#$%&'*+/=?^_`{|}~-]+@[A-Za-z0-9](?:[A-Za-z0-9-]*[A-Za-z0-9])?(?:\.[A-Za-z0-9](?:[A-Za-z0-9-]*[A-Za-z0-9])?)+$", RegexOptions.CultureInvariant)]
    private static partial Regex Plain();

    /// <summary>True for a plain e-mail address ("rahul@example.com"; "Rahul &lt;rahul@example.com&gt;" gives its address through <see cref="Extract"/>).</summary>
    public static bool IsAddress(string? s) => s is not null && Plain().IsMatch(s.Trim());

    /// <summary>The address inside "Name &lt;addr&gt;" or the plain address itself; null when there is none.</summary>
    public static string? Extract(string? s)
    {
        var t = (s ?? "").Trim().Trim('"', '\'');
        var lt = t.LastIndexOf('<'); var gt = t.LastIndexOf('>');
        if (lt >= 0 && gt > lt) t = t[(lt + 1)..gt].Trim();
        if (t.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase)) t = t[7..];
        return IsAddress(t) ? t : null;
    }
}

/// <summary>The classic desktop Outlook through COM (late bound). Every call runs on its own STA thread with a time limit and releases its COM objects.</summary>
public sealed class OutlookMailPort : IMailPort
{
    public const string ProgId = "Outlook.Application";
    private readonly TimeSpan _limit;

    public OutlookMailPort(TimeSpan? limit = null) => _limit = limit ?? TimeSpan.FromSeconds(90);

    /// <summary>The registry facts behind <see cref="QuickStatus"/> (testable without a registry).</summary>
    public sealed record RegistryFacts(bool ComRegistered, IReadOnlyList<string> Profiles, string? DefaultProfile, bool PicksProfileAtStart, bool OutlookRunning);

    public static MailStatus Decide(RegistryFacts f)
    {
        if (!f.ComRegistered) return new(MailProblem.NotInstalled, "the classic desktop Outlook is not installed on this PC");
        if (f.Profiles.Count == 0) return new(MailProblem.NoProfile, "Outlook on this PC has no mail profile yet (no account has been set up in Outlook)");
        if (f.PicksProfileAtStart && !f.OutlookRunning) return new(MailProblem.AsksForProfile, "Outlook is set to ask which profile to use every time it starts");
        return MailStatus.Fine();
    }

    public static RegistryFacts ReadRegistry()
    {
        bool com;
        using (var k = Registry.ClassesRoot.OpenSubKey(ProgId + @"\CLSID")) com = k?.GetValue(null) is string { Length: > 0 };
        var profiles = new List<string>();
        string? def = null;
        using (var office = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Office"))
        {
            foreach (var ver in office?.GetSubKeyNames() ?? Array.Empty<string>())
            {
                if (!Regex.IsMatch(ver, @"^\d+\.\d+$")) continue;
                using var ol = office!.OpenSubKey(ver + @"\Outlook");
                if (ol is null) continue;
                def ??= ol.GetValue("DefaultProfile") as string;
                using var p = ol.OpenSubKey("Profiles");
                if (p is not null) profiles.AddRange(p.GetSubKeyNames());
            }
        }
        using (var legacy = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows NT\CurrentVersion\Windows Messaging Subsystem\Profiles"))
            if (legacy is not null) profiles.AddRange(legacy.GetSubKeyNames());
        bool pick;
        using (var o = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Exchange\Client\Options")) pick = string.Equals(o?.GetValue("PickLogonProfile") as string, "1", StringComparison.Ordinal);
        var running = System.Diagnostics.Process.GetProcessesByName("OUTLOOK").Length > 0;
        return new RegistryFacts(com, profiles.Distinct(StringComparer.OrdinalIgnoreCase).ToList(), def, pick, running);
    }

    public MailStatus QuickStatus()
    {
        try { return Decide(ReadRegistry()); }
        catch (Exception ex) { return new(MailProblem.Failed, "the Outlook settings could not be read (" + ex.GetType().Name + ")"); }
    }

    // ---------------------------------------------------------------- COM plumbing (late binding)

    private static object? Get(object o, string name, params object?[] args) => o.GetType().InvokeMember(name, BindingFlags.GetProperty, null, o, args);
    private static void Set(object o, string name, object? value) => o.GetType().InvokeMember(name, BindingFlags.SetProperty, null, o, new[] { value });
    private static object? Call(object o, string name, params object?[] args) => o.GetType().InvokeMember(name, BindingFlags.InvokeMethod, null, o, args);

    private sealed class ComScope : IDisposable
    {
        private readonly List<object> _all = new();
        public T Keep<T>(T o) { if (o is not null && Marshal.IsComObject(o)) _all.Add(o); return o; }
        public void Dispose()
        {
            for (var i = _all.Count - 1; i >= 0; i--) { try { Marshal.FinalReleaseComObject(_all[i]); } catch (Exception) { } }
            _all.Clear();
        }
    }

    /// <summary>Runs <paramref name="body"/> on a new STA thread with the Outlook application and its MAPI namespace.</summary>
    private Task<T> OnOutlook<T>(Func<object, object, ComScope, T> body, Func<string, T> failure, CancellationToken ct)
    {
        var quick = QuickStatus();
        if (!quick.Usable) return Task.FromResult(failure(quick.Detail ?? "Outlook cannot be used"));
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var th = new Thread(() =>
        {
            using var scope = new ComScope();
            try
            {
                var type = Type.GetTypeFromProgID(ProgId, throwOnError: false);
                if (type is null) { tcs.TrySetResult(failure("the classic desktop Outlook is not installed on this PC")); return; }
                var app = scope.Keep(Activator.CreateInstance(type)!);
                var ns = scope.Keep(Call(app, "GetNamespace", "MAPI")!);
                tcs.TrySetResult(body(app, ns, scope));
            }
            catch (TargetInvocationException ex) when (ex.InnerException is not null) { tcs.TrySetResult(failure("Outlook refused: " + Clean(ex.InnerException.Message))); }
            catch (Exception ex) { tcs.TrySetResult(failure("Outlook could not be used: " + Clean(ex.Message))); }
        }) { IsBackground = true, Name = "vaani-outlook" };
        th.SetApartmentState(ApartmentState.STA);
        th.Start();
        return WaitAsync(tcs.Task, failure, ct);
    }

    private async Task<T> WaitAsync<T>(Task<T> task, Func<string, T> failure, CancellationToken ct)
    {
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var done = await Task.WhenAny(task, Task.Delay(_limit, timer.Token)).ConfigureAwait(false);
        timer.Cancel();
        ct.ThrowIfCancellationRequested();
        return done == task ? await task.ConfigureAwait(false) : failure($"Outlook did not answer within {(int)_limit.TotalSeconds} seconds (it may be showing a question on the screen)");
    }

    private static string Clean(string s) => VAANI.Brain.Conversation.ConversationText.Clip(s, 200);

    private static MailAccountInfo? DefaultAccount(object ns, ComScope scope)
    {
        var accounts = scope.Keep(Get(ns, "Accounts")!);
        var count = Convert.ToInt32(Get(accounts, "Count"));
        if (count == 0) return null;
        string? defStore = null;
        try { var st = scope.Keep(Get(ns, "DefaultStore")); defStore = st is null ? null : Get(st, "StoreID") as string; } catch (Exception) { }
        MailAccountInfo? first = null;
        for (var i = 1; i <= count; i++)
        {
            var a = scope.Keep(Get(accounts, "Item", i)!);
            var info = new MailAccountInfo(Get(a, "DisplayName") as string ?? "", Get(a, "SmtpAddress") as string ?? "");
            first ??= info;
            if (defStore is null) continue;
            try
            {
                var ds = scope.Keep(Get(a, "DeliveryStore"));
                if (ds is not null && string.Equals(Get(ds, "StoreID") as string, defStore, StringComparison.Ordinal)) return info;
            }
            catch (Exception) { }
        }
        return first;
    }

    public Task<MailStatus> StatusAsync(CancellationToken ct) => OnOutlook((_, ns, scope) =>
        DefaultAccount(ns, scope) is { } acc ? MailStatus.Fine(acc) : new MailStatus(MailProblem.NoAccount, "Outlook has a profile but no mail account in it"),
        why => new MailStatus(MailProblem.Failed, why), ct);

    private static string? AddressOf(object entry, ComScope scope)
    {
        // olExchangeUserAddressEntry (0) / olExchangeRemoteUserAddressEntry (5): the SMTP address is on the Exchange user
        var kind = Convert.ToInt32(Get(entry, "AddressEntryUserType"));
        if (kind is 0 or 5)
        {
            var ex = scope.Keep(Call(entry, "GetExchangeUser"));
            if (ex is not null && Get(ex, "PrimarySmtpAddress") is string { Length: > 0 } smtp) return smtp;
        }
        return Get(entry, "Address") as string;
    }

    public Task<MailResolution> ResolveAsync(string said, CancellationToken ct) => OnOutlook((_, ns, scope) =>
    {
        var r = scope.Keep(Call(ns, "CreateRecipient", said)!);
        if (Call(r, "Resolve") is true && Get(r, "Resolved") is true)
        {
            var e = scope.Keep(Get(r, "AddressEntry")!);
            var addr = AddressOf(e, scope);
            if (MailAddress.IsAddress(addr)) return new MailResolution(said, addr, Get(e, "Name") as string, Array.Empty<string>(), null);
        }
        // not one clear match: the contacts whose name or address contains the words (olFolderContacts = 10), all of them
        var found = new List<string>();
        var folder = scope.Keep(Call(ns, "GetDefaultFolder", 10)!);
        var items = scope.Keep(Get(folder, "Items")!);
        var n = Convert.ToInt32(Get(items, "Count"));
        for (var i = 1; i <= n; i++)
        {
            var it = scope.Keep(Get(items, "Item", i)!);
            string full, mail;
            try { full = Get(it, "FullName") as string ?? ""; mail = Get(it, "Email1Address") as string ?? ""; } catch (Exception) { continue; }   // a distribution list
            if (MailAddress.IsAddress(mail) && (full.Contains(said, StringComparison.OrdinalIgnoreCase) || mail.Contains(said, StringComparison.OrdinalIgnoreCase)))
                found.Add($"{full} <{mail}>");
        }
        if (found.Count == 1) return new MailResolution(said, MailAddress.Extract(found[0]), found[0][..found[0].LastIndexOf('<')].Trim(), found, null);
        return new MailResolution(said, null, null, found, found.Count == 0 ? $"no contact or address-book entry matches \"{said}\"" : $"{found.Count} contacts match \"{said}\"");
    }, why => new MailResolution(said, null, null, Array.Empty<string>(), why), ct);

    private static object Build(object app, MailMessage m, ComScope scope)
    {
        var mail = scope.Keep(Call(app, "CreateItem", 0)!);   // olMailItem
        Set(mail, "To", string.Join("; ", m.To));
        if (m.Cc.Count > 0) Set(mail, "CC", string.Join("; ", m.Cc));
        Set(mail, "Subject", m.Subject);
        Set(mail, "Body", m.Body);
        var atts = scope.Keep(Get(mail, "Attachments")!);
        foreach (var p in m.Attachments) scope.Keep(Call(atts, "Add", p));
        var recips = scope.Keep(Get(mail, "Recipients")!);
        if (Call(recips, "ResolveAll") is not true) throw new InvalidOperationException("Outlook could not resolve every recipient address");
        return mail;
    }

    public Task<MailDraftResult> CreateDraftAsync(MailMessage message, bool show, CancellationToken ct) => OnOutlook((app, _, scope) =>
    {
        var mail = Build(app, message, scope);
        Call(mail, "Save");
        var id = Get(mail, "EntryID") as string;
        if (show) Call(mail, "Display", false);
        return new MailDraftResult(true, null, id);
    }, why => new MailDraftResult(false, why, null), ct);

    public Task<MailSendResult> SendAsync(MailMessage message, CancellationToken ct) => OnOutlook((app, ns, scope) =>
    {
        var from = DefaultAccount(ns, scope);
        if (from is null) return new MailSendResult(false, "Outlook has a profile but no mail account in it", null);
        var mail = Build(app, message, scope);
        Call(mail, "Send");
        return new MailSendResult(true, null, from.Address.Length > 0 ? from.Address : from.DisplayName);
    }, why => new MailSendResult(false, why, null), ct);

    public Task<bool> DeleteDraftAsync(string draftId, CancellationToken ct) => OnOutlook((_, ns, scope) =>
    {
        var item = scope.Keep(Call(ns, "GetItemFromID", draftId)!);
        Call(item, "Delete");
        return true;
    }, _ => false, ct);
}
