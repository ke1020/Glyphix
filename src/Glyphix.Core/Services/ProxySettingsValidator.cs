using Glyphix.Core.Configuration;

namespace Glyphix.Core.Services;

/// <summary>代理配置校验（设计文档 §13.2、§22.1）；返回本地化文案键，不返回界面文字。</summary>
public static class ProxySettingsValidator
{
    public const string HostRequired = "Settings.Proxy.Error.HostRequired";
    public const string PortRequired = "Settings.Proxy.Error.PortRequired";
    public const string PortInvalid = "Settings.Proxy.Error.PortInvalid";

    public static IReadOnlyList<string> Validate(ProxySettings? settings)
    {
        // 开关关闭时地址/端口不参与校验：值会保留，但本次不启用代理。
        if (settings is null || !settings.Enabled)
        {
            return [];
        }

        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(settings.Host))
        {
            errors.Add(HostRequired);
        }

        if (settings.Port is null)
        {
            errors.Add(PortRequired);
        }
        else if (settings.Port is < 1 or > 65535)
        {
            errors.Add(PortInvalid);
        }

        return errors;
    }
}
