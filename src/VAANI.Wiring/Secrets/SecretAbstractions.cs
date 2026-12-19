// Ports of the secret store: the at-rest protector (production: Windows DPAPI, CurrentUser scope) 
// injected so tests never touch DPAPI state or a key file.
using VAANI.App.Core;
using VAANI.Security;

namespace VAANI.Wiring.Secrets;

/// <summary>Encrypts / decrypts a secret for storage on disk.</summary>
public interface ISecretProtector
{
    string Protect(string plain);
    string Unprotect(string cipher);
}

/// <summary>Windows DPAPI, CurrentUser scope (CryptProtectData via the existing <see cref="WindowsDpapiSecretStore"/>, UI forbidden).</summary>
public sealed class DpapiSecretProtector : ISecretProtector
{
    private readonly WindowsDpapiSecretStore _store;
    public DpapiSecretProtector(WindowsDpapiSecretStore? store = null) => _store = store ?? new WindowsDpapiSecretStore();
    public string Protect(string plain) => _store.ProtectString(plain);
    public string Unprotect(string cipher) => _store.UnprotectString(cipher);
}
