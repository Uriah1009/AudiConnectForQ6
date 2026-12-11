using System.Security.Cryptography;
using System.Text;

namespace AudiConnect;

// Separate local storage; only the authenticated backend may retrieve a PIN for Audi.
public sealed class AccessPinSettings(PrivateData data)
{
    string LivePath => Path.Combine(data.Path, "access-pin.dpapi");
    string DemoPath => Path.Combine(data.Path, "access-demo.enabled");
    public bool DemoConfigured => File.Exists(DemoPath);
    public static bool ValidPin(string? value) => value is { Length: 4 } && value.All(c => c >= '0' && c <= '9');
    public void SaveDemo(string? pin)
    {
        if (pin != "1234") throw new AudiException("lock_demo_pin_invalid");
        PrivateData.AtomicWrite(DemoPath, "enabled");
    }
    public void ClearDemo() => File.Delete(DemoPath);
    public static void ClearLive(PrivateData data) => File.Delete(Path.Combine(data.Path, "access-pin.dpapi"));
    public void ClearLive() => ClearLive(data);
    static byte[] Entropy(string binding) => SHA256.HashData(Encoding.UTF8.GetBytes("AudiConnect.AccessPin.v1:" + binding));
    public void SaveLive(string? pin, string binding)
    {
        if (!OperatingSystem.IsWindows()) throw new AudiException("pin_windows_required");
        if (!ValidPin(pin)) throw new AudiException("pin_invalid");
        var raw = Encoding.ASCII.GetBytes(pin!);
        try
        {
            var encrypted = ProtectedData.Protect(raw, Entropy(binding), DataProtectionScope.CurrentUser);
            PrivateData.AtomicWrite(LivePath, Convert.ToBase64String(encrypted));
        }
        finally { CryptographicOperations.ZeroMemory(raw); }
    }
    public string ReadLive(string? binding)
    {
        if (!OperatingSystem.IsWindows() || binding is null || !File.Exists(LivePath)) throw new AudiException("lock_pin_not_configured");
        byte[]? raw = null;
        try { raw = ProtectedData.Unprotect(Convert.FromBase64String(File.ReadAllText(LivePath)), Entropy(binding), DataProtectionScope.CurrentUser);
            if (raw.Length != 4 || raw.Any(c => c < 48 || c > 57)) throw new AudiException("lock_pin_not_configured");
            return Encoding.ASCII.GetString(raw);
        } catch (Exception e) when (e is CryptographicException or FormatException or IOException or UnauthorizedAccessException) { throw new AudiException("lock_pin_not_configured"); }
        finally { if (raw != null) CryptographicOperations.ZeroMemory(raw); }
    }
    public bool LiveConfigured(string? binding)
    {
        if (!OperatingSystem.IsWindows() || binding is null || !File.Exists(LivePath)) return false;
        byte[]? raw = null;
        try
        {
            raw = ProtectedData.Unprotect(Convert.FromBase64String(File.ReadAllText(LivePath)), Entropy(binding), DataProtectionScope.CurrentUser);
            return raw.Length == 4 && raw.All(c => c >= 48 && c <= 57);
        }
        catch (CryptographicException) { return false; }
        catch (FormatException) { return false; }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
        finally { if (raw != null) CryptographicOperations.ZeroMemory(raw); }
    }
}
