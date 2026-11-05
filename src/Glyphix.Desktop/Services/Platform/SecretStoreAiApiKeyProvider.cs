using Glyphix.Ai.PostProcess;
using Glyphix.Platform;

namespace Glyphix.Desktop.Services.Platform;

/// <summary>
/// 用 <see cref="ISecretStore"/> 适配 <see cref="IAiApiKeyProvider"/>（设计 §10.2）：
/// Ai 层不引用 Glyphix.Platform，密钥只在需要时读取，不缓存、不进日志。
/// 键名随请求带来：多平台接入时每个接入一条独立密钥。
/// </summary>
public sealed class SecretStoreAiApiKeyProvider : IAiApiKeyProvider
{
    private readonly ISecretStore _secretStore;

    public SecretStoreAiApiKeyProvider(ISecretStore secretStore) => _secretStore = secretStore;

    public async Task<string?> GetAsync(string secretKey, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(secretKey))
        {
            return null;
        }

        var result = await _secretStore.ReadAsync(secretKey, token).ConfigureAwait(false);
        return result.Success ? result.Secret : null;
    }
}
