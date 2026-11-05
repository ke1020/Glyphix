namespace Glyphix.Ai.PostProcess;

/// <summary>
/// API Key 来源（设计 §10.2）：Ai 层不引用 Glyphix.Platform，由组合根用 <c>ISecretStore</c> 适配实现。
/// 键名由 <c>AiPostProcessOptions.ApiKeySecretKey</c> 随请求带来（多平台接入各存各的密钥），
/// 值不进配置文件、不进日志。
/// </summary>
public interface IAiApiKeyProvider
{
    /// <summary>按密钥键名读取；未配置或读取失败返回 null。</summary>
    Task<string?> GetAsync(string secretKey, CancellationToken token);
}
