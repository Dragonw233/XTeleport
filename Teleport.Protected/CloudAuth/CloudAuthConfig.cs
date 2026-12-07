#nullable enable

namespace Teleport.CloudAuth
{
    /// <summary>
    /// 云授权服务端配置。硬编码在混淆程序集里，不暴露给玩家界面。
    ///
    /// 注意：不要把它挪回玩家的 Configuration。玩家可写的配置等于可以把授权服务器
    /// 改成自己的假服务，那整套验证就白做了。
    /// </summary>
    internal static class CloudAuthConfig
    {
#if DEBUG
        /// <summary>调试构建：本机 API（dotnet run 默认 5135）。</summary>
        public const string BaseUrl = "http://localhost:5135";
#else
        /// <summary>
        /// 发布构建：生产授权服务器。**发布前必须替换成真实域名**，
        /// 忘了改的表现是所有玩家 status=offline、功能全灰（旧码默认停用）。
        /// </summary>
        public const string BaseUrl = "https://auth.xtlel.info";
#endif

        /// <summary>自助验证页面地址。玩家点按钮会直接打开它（带 6 位验证码参数）。</summary>
        public const string VerifyUrl = "https://auth.xtlel.info/check/";

        /// <summary>本插件的产品标识，必须和服务端 products 表里的 key 完全一致（小写）。</summary>
        public const string ProductKey = "xteleport";

        /// <summary>心跳间隔（分钟）。功能开关的生效延迟约等于这个值。</summary>
        public const double HeartbeatMinutes = 15;

        /// <summary>
        /// 生产地址还是占位符。用于在日志里把「忘了改域名」这件事显式喊出来，
        /// 而不是让玩家一脸茫然地看着「离线」。
        /// </summary>
        public static bool IsPlaceholderEndpoint =>
            BaseUrl.Contains("example.com", System.StringComparison.OrdinalIgnoreCase) ||
            BaseUrl.Contains("localhost", System.StringComparison.OrdinalIgnoreCase) ||
            BaseUrl.Contains("127.0.0.1", System.StringComparison.Ordinal);
    }
}
