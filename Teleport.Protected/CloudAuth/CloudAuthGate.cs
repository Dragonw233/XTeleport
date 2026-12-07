#nullable enable

using System;
using System.Threading;
using System.Threading.Tasks;
using ECommons.Logging;

namespace Teleport.CloudAuth
{
    /// <summary>
    /// 云授权门面：插件侧只有这一个入口。
    ///
    /// 放在 Teleport.Protected 里是有意的 —— 这个程序集会被 dotNET Reactor 做字符串加密和控制流混淆，
    /// 把「验证」这部分连同授权判定一起放进来，比放在主程序集里更难被直接改 IL 绕掉。
    ///
    /// 用法：
    /// <code>
    /// CloudAuthGate.Initialize(BuildContext, s => SaveSnapshot(s.ToSnapshot()), cached);
    /// await CloudAuthGate.RefreshAsync();
    /// if (CloudAuthGate.IsFeatureEnabled(CloudAuthFeatures.DivePacketTeleport)) { ... }
    /// </code>
    /// </summary>
    public static class CloudAuthGate
    {
        private static readonly object Sync = new();
        private static readonly SemaphoreSlim InFlight = new(1, 1);

        private static CloudAuthState state = new();
        private static CloudAuthClient? client;
        private static RoomClient? roomClient;
        private static Func<CloudAuthContext?>? contextProvider;
        private static Action<CloudAuthState>? onUpdated;
        private static bool initialized;

        /// <summary>当前授权状态。只读，改状态必须走 RefreshAsync。</summary>
        public static CloudAuthState State => state;

        public static bool IsAuthenticated => state.IsAuthenticated;

        public static DateTimeOffset LastCheckedAt => state.CheckedAt;

        /// <summary>许可证到期时间。界面必须显示它，光说「已授权」用户不知道还能用多久。</summary>
        public static DateTimeOffset? ExpiresAt => state.ExpiresAt;

        public static int? DaysUntilExpiry => state.DaysUntilExpiry;

        public static bool IsExpiringSoon(int warningDays = 7) => state.IsExpiringSoon(warningDays);

        public static string DescribeExpiry() =>
            CloudAuthStatusText.DescribeExpiry(state.ExpiresAt, state.DaysUntilExpiry);

        /// <summary>危险功能执行前的唯一判据。</summary>
        public static bool IsFeatureEnabled(string feature) => state.IsFeatureEnabled(feature);

        public static CloudAuthContext? CurrentContext
        {
            get
            {
                try
                {
                    return contextProvider?.Invoke();
                }
                catch (Exception ex)
                {
                    PluginLog.Error($"[XTeleport][云授权] 组装请求上下文失败：{ex}");
                    return null;
                }
            }
        }

        /// <summary>
        /// 初始化。可重复调用（例如用户在设置里改了服务地址），不会丢掉已有状态。
        /// </summary>
        /// <param name="provider">每次刷新时组装请求上下文（服务地址、installationId、机器码、角色）。</param>
        /// <param name="updated">状态更新后的回调，用来把结论写回插件配置。</param>
        /// <param name="cached">上次退出时缓存的结论，用于断网时保持可用。</param>
        public static void Initialize(
            Func<CloudAuthContext?> provider,
            Action<CloudAuthState>? updated = null,
            CloudAuthSnapshot? cached = null)
        {
            lock (Sync)
            {
                contextProvider = provider;
                onUpdated = updated;

                if (!initialized)
                {
                    state.Restore(cached);
                    initialized = true;
                }
                else if (cached is not null && !state.IsAuthenticated &&
                         state.Status is CloudAuthStatuses.Unknown or CloudAuthStatuses.Offline)
                {
                    // 已经在跑的时候再次 Initialize，只在状态还是空白时补一次缓存。
                    state.Restore(cached);
                }
            }
        }

        /// <summary>刷新一次授权（= 一次 /v1/register）。返回服务端结论，永不抛异常。</summary>
        public static async Task<RegisterResponseDto> RefreshAsync(CancellationToken cancellationToken = default)
        {
            if (!initialized)
                return RegisterResponseDto.Fail(CloudAuthStatuses.Unknown, "云授权模块尚未初始化。");

            var entered = await InFlight.WaitAsync(0, cancellationToken).ConfigureAwait(false);
            if (!entered)
                return RegisterResponseDto.Fail("busy", "已有一次授权刷新正在进行。");

            try
            {
                var context = CurrentContext;
                if (context is null)
                    return Transient("无法获取授权请求上下文。");

                if (string.IsNullOrWhiteSpace(context.InstallationId))
                    return Transient("installationId 未初始化，已跳过本次授权刷新。");

                var response = await EnsureClient(context.BaseUrl)
                    .RegisterAsync(new RegisterRequestDto
                    {
                        InstallationId = context.InstallationId.Trim(),
                        DeviceFingerprintHash = TrimTo(context.MachineCode, 256),
                        ProductKey = string.IsNullOrWhiteSpace(context.ProductKey) ? "xteleport" : context.ProductKey.Trim(),
                        GameAccount = context.GameAccount
                    }, cancellationToken)
                    .ConfigureAwait(false);

                if (CloudAuthStatuses.IsTerminal(response.Status))
                {
                    state.Apply(response);
                    PluginLog.Log(
                        $"[XTeleport][云授权] status={state.Status} player={state.PlayerName ?? "<无>"} " +
                        $"features=[{string.Join(",", state.Features)}] msg={state.Message ?? "<无>"}");
                }
                else
                {
                    // timeout / offline：不覆盖既有结论，只是把原因记下来。
                    state.ApplyTransientFailure(response.Message ?? response.Status);
                    PluginLog.Warning($"[XTeleport][云授权] 本次未拿到业务结论：{response.Status} {response.Message}");
                }

                NotifyUpdated();
                return response;
            }
            catch (OperationCanceledException)
            {
                return Transient("授权刷新已取消。");
            }
            catch (Exception ex)
            {
                PluginLog.Error($"[XTeleport][云授权] 刷新异常：{ex}");
                return Transient($"授权刷新异常：{ex.Message}");
            }
            finally
            {
                InFlight.Release();
            }
        }

        /// <summary>心跳间隔，值来自 CloudAuthConfig，主程序集不接触常量本身。</summary>
        public static double HeartbeatMinutes => CloudAuthConfig.HeartbeatMinutes;

        /// <summary>自助验证页面地址。</summary>
        public static string VerifyUrl => CloudAuthConfig.VerifyUrl;

        /// <summary>
        /// 遥控房间客户端。服务地址同样封在 <see cref="CloudAuthConfig"/> 里，
        /// 主程序集拿到的只是一个已经配好 BaseUrl 的客户端，改不到服务器地址。
        /// </summary>
        public static RoomClient CreateRoomClient()
        {
            lock (Sync)
            {
                roomClient ??= new RoomClient(CloudAuthClient.NormalizeBaseUrl(CloudAuthConfig.BaseUrl));
                return roomClient;
            }
        }

        /// <summary>
        /// 换一个 6 位验证码（玩家在网页粘贴，或直接用带 code 参数的链接打开）。
        /// 失败不抛异常，返回带 Message 的结果，插件可以降级成「手填三项」。
        /// </summary>
        public static async Task<SelfCodeResult> RequestSelfCodeAsync(
            string characterName,
            int worldId,
            string? machineCode,
            CancellationToken cancellationToken = default)
        {
            try
            {
                return await EnsureClient(CloudAuthConfig.BaseUrl)
                    .RequestSelfCodeAsync(characterName, worldId, machineCode, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                PluginLog.Error($"[XTeleport][云授权] 生成验证码失败：{ex}");
                return new SelfCodeResult { Message = ex.Message };
            }
        }

        /// <summary>
        /// 组装一次上报上下文。服务地址和插件标识（CloudAuthConfig）留在本程序集内，
        /// 主程序集只提供 installationId、机器码和角色信息，不接触服务器地址。
        /// </summary>
        public static CloudAuthContext? BuildContext(
            string installationId,
            string? machineCode,
            GameAccountDto? gameAccount,
            bool enabled = true)
        {
            if (!enabled)
                return null;

            if (CloudAuthConfig.IsPlaceholderEndpoint)
            {
                // 发布构建里忘了改域名时，日志要明确指名道姓，别只表现成「离线」。
                PluginLog.Error(
                    $"[XTeleport][云授权] 授权服务器地址还是占位值（{CloudAuthConfig.BaseUrl}），" +
                    "所有玩家都会注册失败。发布前请在 CloudAuthConfig 里填生产域名。");
            }

            return new CloudAuthContext
            {
                BaseUrl = CloudAuthClient.NormalizeBaseUrl(CloudAuthConfig.BaseUrl),
                ProductKey = CloudAuthConfig.ProductKey,
                InstallationId = installationId,
                MachineCode = machineCode,
                GameAccount = gameAccount
            };
        }

        /// <summary>服务地址变了就换一个 HttpClient（HttpClient 的 BaseAddress 不可变）。</summary>
        private static CloudAuthClient EnsureClient(string? baseUrl)
        {
            var normalized = CloudAuthClient.NormalizeBaseUrl(baseUrl);

            lock (Sync)
            {
                if (client is not null && string.Equals(client.BaseUrl, normalized, StringComparison.OrdinalIgnoreCase))
                    return client;

                client?.Dispose();
                client = new CloudAuthClient(normalized);
                PluginLog.Log($"[XTeleport][云授权] 授权服务器：{client.BaseUrl}");
                return client;
            }
        }

        private static RegisterResponseDto Transient(string reason)
        {
            state.ApplyTransientFailure(reason);
            NotifyUpdated();
            return RegisterResponseDto.Fail(CloudAuthStatuses.Offline, reason);
        }

        private static void NotifyUpdated()
        {
            try
            {
                onUpdated?.Invoke(state);
            }
            catch (Exception ex)
            {
                PluginLog.Error($"[XTeleport][云授权] 保存授权状态失败：{ex}");
            }
        }

        private static string? TrimTo(string? value, int maxLength)
        {
            if (string.IsNullOrWhiteSpace(value))
                return null;

            var trimmed = value.Trim();
            return trimmed.Length <= maxLength ? trimmed : trimmed[..maxLength];
        }

        /// <summary>
        /// 界面用：把 features 拼成一行人话。诊断这类后台能力会被过滤掉，
        /// 用户只需要看到「普通传送、潜水传送包、组队传送」。
        /// </summary>
        public static string DescribeFeatures() => CloudAuthStatusText.DescribeFeatures(state.Features);

        public static void Dispose()
        {
            lock (Sync)
            {
                client?.Dispose();
                client = null;
                roomClient?.Dispose();
                roomClient = null;
                contextProvider = null;
                onUpdated = null;
            }
        }
    }
}
