using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace MyDict.Services;

/// <summary>A key-store failure. The message is user-facing and never contains the key.</summary>
public sealed class SecretStoreException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Stores the DeepSeek API key encrypted with Windows DPAPI (current user scope) in its own file,
/// separate from settings.json. Only the current Windows user on this PC can decrypt it.
/// </summary>
public sealed class SecretStore(string path)
{
    private static readonly byte[] Entropy = "MyDict.DeepSeekApiKey.v1"u8.ToArray();

    public static string DefaultPath => Path.Combine(Path.GetDirectoryName(AppSettings.FilePath)!, "deepseek.key");

    public string FilePath { get; } = path;

    /// <summary>False only when no key has been saved; a damaged file still counts as configured.</summary>
    public bool HasKey => File.Exists(FilePath);

    /// <summary>Basic shape check before saving; does not contact DeepSeek.</summary>
    public static string? Validate(string? key)
    {
        string k = key?.Trim() ?? "";
        if (k.Length == 0) return "请输入 API Key。";
        if (k.Any(c => char.IsWhiteSpace(c) || c > '\u007E' || c < '\u0021')) return "API Key 只能包含英文字母、数字和符号，不能有空格或中文。";
        if (k.Length < 20 || k.Length > 200) return "API Key 长度不正确，请从 DeepSeek 开放平台完整复制。";
        return null;
    }

    public void Save(string key)
    {
        string? error = Validate(key);
        if (error != null) throw new SecretStoreException(error);
        byte[] plain = Encoding.UTF8.GetBytes(key.Trim());
        try
        {
            byte[] cipher = ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser);
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            string tmp = FilePath + ".tmp";
            File.WriteAllBytes(tmp, cipher);
            File.Move(tmp, FilePath, overwrite: true);
        }
        catch (CryptographicException ex)
        {
            throw new SecretStoreException("Windows 数据保护 (DPAPI) 加密失败，API Key 未保存。", ex);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new SecretStoreException($"无法写入密钥文件（{ex.GetType().Name}），API Key 未保存。", ex);
        }
        finally
        {
            Array.Clear(plain);
        }
    }

    /// <summary>
    /// Returns the key, or null when none has been saved.
    /// Throws <see cref="SecretStoreException"/> when the file exists but cannot be read or decrypted.
    /// </summary>
    public string? Load()
    {
        byte[] cipher;
        try
        {
            if (!File.Exists(FilePath)) return null;
            cipher = File.ReadAllBytes(FilePath);
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new SecretStoreException($"无法读取已保存的 DeepSeek API Key（{ex.GetType().Name}）。请在设置中删除后重新输入。", ex);
        }

        byte[]? plain = null;
        try
        {
            plain = ProtectedData.Unprotect(cipher, Entropy, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(plain);
        }
        catch (CryptographicException ex)
        {
            throw new SecretStoreException(
                "无法解密已保存的 DeepSeek API Key（可能文件已损坏，或换了 Windows 用户/电脑）。请在设置中删除后重新输入。", ex);
        }
        finally
        {
            if (plain != null) Array.Clear(plain);
        }
    }

    public void Delete()
    {
        try
        {
            File.Delete(FilePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new SecretStoreException($"无法删除密钥文件（{ex.GetType().Name}）。", ex);
        }
    }
}
