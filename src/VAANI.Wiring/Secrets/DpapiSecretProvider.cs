// ISecretProvider over DPAPI files under the Vaani data dir (W3-A wave-4 wiring list). One protected file per secret name:
//   <dir>/<name>.secret  = base64 ciphertext (DPAPI CurrentUser). The plain value is never written, logged, returned by ToString,
//   or placed in an exception / result message.
using System.Diagnostics.CodeAnalysis;
using VAANI.Brain.Gateway;

namespace VAANI.Wiring.Secrets;

public enum SecretStatus
{
    /// <summary>The operation worked / the secret is present.</summary>
    Available,
    /// <summary>Known name, nothing stored.</summary>
    NotSet,
    /// <summary>Not one of the known key names (openrouter_key / openai_key / claude_key / gemini_key).</summary>
    UnknownName,
    /// <summary>A stored blob exists but cannot be decrypted (other user / corrupt).</summary>
    Unreadable,
    /// <summary>The disk write / delete failed.</summary>
    StoreFailed,
    /// <summary>The value given is empty or too long.</summary>
    InvalidValue
}

/// <summary>Outcome of a secret operation. Never carries the value.</summary>
public sealed record SecretResult(string Name, SecretStatus Status, string Message)
{
    public bool Ok => Status == SecretStatus.Available;
    public override string ToString() => $"SecretResult {{ Name = {Name}, Status = {Status}, Message = {Message} }}";
}

public sealed class DpapiSecretProvider : ISecretProvider
{
    public const int MaxValueLength = 4096;

    private readonly string _dir;
    private readonly ISecretProtector _protector;
    private readonly object _gate = new();

    public DpapiSecretProvider(string directory, ISecretProtector protector)
    {
        if (string.IsNullOrWhiteSpace(directory)) throw new ArgumentException("directory is required.", nameof(directory));
        _dir = Path.GetFullPath(directory);
        _protector = protector ?? throw new ArgumentNullException(nameof(protector));
    }

    public override string ToString() => "DpapiSecretProvider { values hidden }";

    /// <summary>The gateway interface. False for an unknown name, an unset name or an unreadable blob (the gateway then reports MissingKey).</summary>
    public bool TryGetSecret(string name, [NotNullWhen(true)] out SecretValue? value) => Resolve(name, out value).Ok;

    /// <summary>Like <see cref="TryGetSecret"/> but says WHY a secret is not available. The value is only in <paramref name="value"/>.</summary>
    public SecretResult Resolve(string name, out SecretValue? value)
    {
        value = null;
        if (!SecretNames.IsKnown(name))
            return new SecretResult(name ?? "", SecretStatus.UnknownName, "No such secret name.");
        var path = PathOf(name);
        string cipher;
        lock (_gate)
        {
            try
            {
                if (!File.Exists(path)) return new SecretResult(name, SecretStatus.NotSet, "Not set.");
                cipher = File.ReadAllText(path).Trim();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { return new SecretResult(name, SecretStatus.Unreadable, $"Secret file could not be read ({ex.GetType().Name})."); }
        }
        if (cipher.Length == 0) return new SecretResult(name, SecretStatus.NotSet, "Not set.");
        try
        {
            var plain = _protector.Unprotect(cipher);
            if (string.IsNullOrWhiteSpace(plain)) return new SecretResult(name, SecretStatus.NotSet, "Not set.");
            value = new SecretValue(plain);
            return new SecretResult(name, SecretStatus.Available, "Available.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new SecretResult(name, SecretStatus.Unreadable, $"Stored secret could not be decrypted ({ex.GetType().Name}); enter it again.");
        }
    }

    public bool Has(string name) => Resolve(name, out _).Ok;

    /// <summary>Stores a secret (trimmed).</summary>
    public SecretResult Set(string name, string value)
    {
        if (!SecretNames.IsKnown(name)) return new SecretResult(name ?? "", SecretStatus.UnknownName, "No such secret name.");
        var v = (value ?? "").Trim();
        if (v.Length == 0) return new SecretResult(name, SecretStatus.InvalidValue, "The key is empty.");
        if (v.Length > MaxValueLength) return new SecretResult(name, SecretStatus.InvalidValue, $"The key is longer than {MaxValueLength} characters.");
        try
        {
            var cipher = _protector.Protect(v);
            lock (_gate)
            {
                Directory.CreateDirectory(_dir);
                var path = PathOf(name);
                var tmp = path + ".tmp";
                File.WriteAllText(tmp, cipher);
                File.Move(tmp, path, overwrite: true);
            }
            return new SecretResult(name, SecretStatus.Available, "Saved (encrypted for this Windows user).");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new SecretResult(name, SecretStatus.StoreFailed, $"Could not save the key ({ex.GetType().Name}).");
        }
    }

    /// <summary>Removes a stored secret. Deleting a name that is not set is a success with NotSet status.</summary>
    public SecretResult Delete(string name)
    {
        if (!SecretNames.IsKnown(name)) return new SecretResult(name ?? "", SecretStatus.UnknownName, "No such secret name.");
        try
        {
            lock (_gate)
            {
                var path = PathOf(name);
                if (!File.Exists(path)) return new SecretResult(name, SecretStatus.NotSet, "Was not set.");
                File.Delete(path);
            }
            return new SecretResult(name, SecretStatus.NotSet, "Removed.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new SecretResult(name, SecretStatus.StoreFailed, $"Could not remove the key ({ex.GetType().Name}).");
        }
    }

    private string PathOf(string name) => Path.Combine(_dir, name + ".secret");
}
