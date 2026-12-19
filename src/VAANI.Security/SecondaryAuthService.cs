using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace VAANI.Security;

/// <summary>Outcome of a PIN check (Wave 7, EXB-16 / EXB-17 / EXB-24).</summary>
public enum PinCheckOutcome
{
    /// <summary>The PIN matched.</summary>
    Accepted,
    /// <summary>No PIN is configured, so the PIN step is optional (documented behaviour).</summary>
    NotConfigured,
    /// <summary>The PIN did not match (also: empty, or carrying control / invisible characters).</summary>
    Wrong,
    /// <summary>Too many wrong PINs in a row: every check is refused until the lockout ends, even the right PIN.</summary>
    LockedOut,
    /// <summary>The stored PIN record cannot be read; fails closed (no PIN is accepted) until the PIN is set again.</summary>
    CorruptRecord,
}

/// <summary>Result of <see cref="SecondaryAuthService.Check"/>, with the reason in English, Hindi and Hinglish.</summary>
public sealed record PinCheckResult(PinCheckOutcome Outcome, TimeSpan RetryAfter, string ReasonEnglish, string ReasonHindi, string ReasonHinglish)
{
    public bool Allowed => Outcome is PinCheckOutcome.Accepted or PinCheckOutcome.NotConfigured;
}

/// <summary>
/// Optional secondary PIN authentication for Level 4 (Sensitive) operations.
/// Stores only a salted PBKDF2-SHA256 hash (encrypted via DPAPI when persisted).
/// Wave 7: a corrupt stored record fails closed without throwing (EXB-16); after <see cref="MaxFailures"/> wrong PINs in a row every
/// check is refused for <see cref="LockoutDuration"/> on the injected clock (EXB-17); a PIN that carries a control or invisible
/// character (for example a trailing NUL) is never equal to the stored PIN (EXB-24).
/// </summary>
public sealed class SecondaryAuthService
{
    private const int Iterations = 100_000;
    private const int SaltBytes = 16;
    private const int HashBytes = 32;

    /// <summary>Wrong PINs in a row that start a lockout.</summary>
    public const int MaxFailures = 5;

    /// <summary>How long every PIN check is refused after <see cref="MaxFailures"/> wrong PINs.</summary>
    public static readonly TimeSpan LockoutDuration = TimeSpan.FromSeconds(60);

    private readonly object _sync = new();
    private readonly TimeProvider _clock;
    private string? _storedHashRecord; // format: base64(salt):base64(hash)
    private int _failures;
    private DateTimeOffset? _lockedUntil;

    public SecondaryAuthService() : this(TimeProvider.System)
    {
    }

    /// <summary>Uses <paramref name="clock"/> for the lockout window (tests pass a fake clock).</summary>
    public SecondaryAuthService(TimeProvider clock)
    {
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    }

    public bool IsPinConfigured
    {
        get { lock (_sync) return !string.IsNullOrWhiteSpace(_storedHashRecord); }
    }

    /// <summary>True while the wrong-PIN lockout is active.</summary>
    public bool IsLockedOut
    {
        get { lock (_sync) return LockRemaining() > TimeSpan.Zero; }
    }

    public string SetPin(string pin)
    {
        if (string.IsNullOrWhiteSpace(pin) || pin.Trim().Length < 4)
            throw new ArgumentException("Security PIN must be at least 4 characters.", nameof(pin));
        if (HasHiddenCharacters(pin))
            throw new ArgumentException("Security PIN must not contain control or invisible characters.", nameof(pin));

        var salt = RandomNumberGenerator.GetBytes(SaltBytes);
        var hash = Derive(pin.Trim(), salt);
        var record = $"{Convert.ToBase64String(salt)}:{Convert.ToBase64String(hash)}";
        lock (_sync)
        {
            _storedHashRecord = record;
            _failures = 0;
            _lockedUntil = null;
        }
        return record;
    }

    public void LoadHashRecord(string? record)
    {
        lock (_sync) _storedHashRecord = string.IsNullOrWhiteSpace(record) ? null : record;
    }

    public void ClearPin()
    {
        lock (_sync)
        {
            _storedHashRecord = null;
            _failures = 0;
            _lockedUntil = null;
        }
    }

    public bool VerifyPin(string? candidatePin) => Check(candidatePin).Allowed;

    /// <summary>Checks a PIN and says why it was refused. Never throws, whatever the stored record or the candidate.</summary>
    public PinCheckResult Check(string? candidatePin)
    {
        lock (_sync)
        {
            var record = _storedHashRecord;
            if (string.IsNullOrWhiteSpace(record)) return Result(PinCheckOutcome.NotConfigured); // PIN not configured -> optional

            var remaining = LockRemaining();
            if (remaining > TimeSpan.Zero) return Result(PinCheckOutcome.LockedOut, remaining);

            if (!TryParse(record, out var salt, out var expected)) return Result(PinCheckOutcome.CorruptRecord);

            var ok = !string.IsNullOrWhiteSpace(candidatePin) && !HasHiddenCharacters(candidatePin)
                && CryptographicOperations.FixedTimeEquals(expected, Derive(candidatePin.Trim(), salt));
            if (ok)
            {
                _failures = 0;
                return Result(PinCheckOutcome.Accepted);
            }

            _failures++;
            if (_failures >= MaxFailures)
            {
                _failures = 0;
                _lockedUntil = _clock.GetUtcNow() + LockoutDuration;
                return Result(PinCheckOutcome.LockedOut, LockoutDuration);
            }
            return Result(PinCheckOutcome.Wrong);
        }
    }

    private TimeSpan LockRemaining()
    {
        if (_lockedUntil is not { } until) return TimeSpan.Zero;
        var left = until - _clock.GetUtcNow();
        if (left > TimeSpan.Zero) return left;
        _lockedUntil = null;
        return TimeSpan.Zero;
    }

    private static byte[] Derive(string pin, byte[] salt) =>
        Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(pin), salt, Iterations, HashAlgorithmName.SHA256, HashBytes);

    private static bool TryParse(string record, out byte[] salt, out byte[] hash)
    {
        salt = [];
        hash = [];
        var parts = record.Split(':');
        if (parts.Length != 2) return false;
        try
        {
            salt = Convert.FromBase64String(parts[0]);
            hash = Convert.FromBase64String(parts[1]);
        }
        catch (FormatException)
        {
            return false;
        }
        return salt.Length >= 8 && hash.Length == HashBytes;
    }

    // control (NUL, CR, ...), format (zero-width, BOM) and other invisible code points never belong in a PIN
    private static bool HasHiddenCharacters(string s)
    {
        foreach (var c in s)
        {
            var cat = char.GetUnicodeCategory(c);
            if (cat is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.Surrogate
                or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned)
                return true;
        }
        return false;
    }

    private static PinCheckResult Result(PinCheckOutcome o, TimeSpan retry = default)
    {
        var secs = (int)Math.Ceiling(retry.TotalSeconds);
        return o switch
        {
            PinCheckOutcome.Accepted => new(o, retry, "PIN accepted.", "पिन सही है।", "PIN sahi hai."),
            PinCheckOutcome.NotConfigured => new(o, retry, "No security PIN is set.", "कोई सुरक्षा पिन सेट नहीं है।", "Koi security PIN set nahi hai."),
            PinCheckOutcome.Wrong => new(o, retry, "That PIN is not correct.", "यह पिन सही नहीं है।", "Yeh PIN sahi nahi hai."),
            PinCheckOutcome.LockedOut => new(o, retry,
                $"Too many wrong PINs. Try again in {secs} seconds.",
                $"बहुत बार गलत पिन डाला गया। {secs} सेकंड बाद फिर कोशिश करें।",
                $"Bahut baar galat PIN daala gaya. {secs} second baad phir koshish karein."),
            _ => new(o, retry,
                "The saved security PIN cannot be read. Please set the PIN again in Settings.",
                "सहेजा गया सुरक्षा पिन पढ़ा नहीं जा सका। कृपया सेटिंग्स में पिन फिर से सेट करें।",
                "Saved security PIN padha nahi ja saka. Please Settings mein PIN dobara set karein."),
        };
    }
}
