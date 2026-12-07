#nullable enable

using System;
using System.Collections.Generic;

namespace Teleport.CloudAuth
{
    /// <summary>
    /// 服务端产品的功能名。这些字符串必须和后台 products.features 完全一致（区分大小写），
    /// 否则 <see cref="CloudAuthState.IsFeatureEnabled"/> 永远返回 false。
    /// </summary>
    public static class CloudAuthFeatures
    {
        public const string NormalTeleport = "NormalTeleport";
        public const string DivePacketTeleport = "DivePacketTeleport";
        public const string PartyTeleport = "PartyTeleport";
        public const string Diagnostics = "Diagnostics";

        /// <summary>
        /// 遥控房间（多人联动传送）。默认不发放：管理员在后台按许可证单独勾选，
        /// 没勾的人连建房都建不了，也就不会占服务器流量。
        /// </summary>
        public const string RemoteControl = "RemoteControl";
    }

    /// <summary>
    /// /v1/register 的返回状态。前 8 个是「服务端给了明确业务结论」，必须覆盖本地状态；
    /// timeout / offline 只是网络问题，绝不能据此锁用户。
    /// </summary>
    public static class CloudAuthStatuses
    {
        public const string Ok = "ok";
        public const string Banned = "banned";
        public const string Expired = "expired";
        public const string Suspended = "suspended";
        public const string Revoked = "revoked";
        public const string DeviceLimitExceeded = "device_limit_exceeded";
        public const string RegistrationDisabled = "registration_disabled";
        public const string UnknownProduct = "unknown_product";
        public const string InvalidRequest = "invalid_request";
        public const string InvalidLicense = "invalid_license";

        /// <summary>客户端本地状态：从未成功拿到结论。</summary>
        public const string Unknown = "unknown";

        /// <summary>客户端本地状态：网络失败且本地没有历史结论。</summary>
        public const string Offline = "offline";

        /// <summary>客户端本地状态：请求超时。</summary>
        public const string Timeout = "timeout";

        public static bool IsTerminal(string? status)
        {
            switch (status)
            {
                case Ok:
                case Banned:
                case Expired:
                case Suspended:
                case Revoked:
                case DeviceLimitExceeded:
                case RegistrationDisabled:
                case UnknownProduct:
                case InvalidRequest:
                case InvalidLicense:
                    return true;
                default:
                    return false;
            }
        }
    }

    /// <summary>游戏角色信息。角色名 + 服务器是服务端认人的主要依据（见 docs/player-identity.md）。</summary>
    public sealed class GameAccountDto
    {
        public string? CharacterName { get; set; }
        public int? WorldId { get; set; }
        public string? WorldName { get; set; }
        public int? TerritoryId { get; set; }
        public string? ContentIdHash { get; set; }

        public bool HasCharacter =>
            !string.IsNullOrWhiteSpace(CharacterName) && WorldId is > 0;
    }

    /// <summary>一次 /v1/register 请求所需的全部输入，由插件在刷新时组装。</summary>
    public sealed class CloudAuthContext
    {
        public string BaseUrl { get; set; } = "";
        public string ProductKey { get; set; } = "xteleport";
        public string InstallationId { get; set; } = "";
        public string? MachineCode { get; set; }
        public GameAccountDto? GameAccount { get; set; }
    }

    public sealed class RegisterRequestDto
    {
        public string InstallationId { get; set; } = "";
        public string? DeviceFingerprintHash { get; set; }
        public string ProductKey { get; set; } = "xteleport";
        public GameAccountDto? GameAccount { get; set; }
    }

    /// <summary>插件换到的 6 位验证码：玩家在网页粘贴（或直接用带 code 参数的链接打开）。</summary>
    public sealed class SelfCodeResult
    {
        public string? Code { get; set; }
        public DateTimeOffset? ExpiresAt { get; set; }
        public string? Message { get; set; }

        public bool HasCode => !string.IsNullOrWhiteSpace(Code);
    }

    public sealed class RegisterResponseDto
    {
        public string Status { get; set; } = CloudAuthStatuses.Unknown;
        public string? PlayerName { get; set; }
        public string? LicenseId { get; set; }
        public string[] Features { get; set; } = Array.Empty<string>();
        public string[] Products { get; set; } = Array.Empty<string>();
        public string? Message { get; set; }

        /// <summary>许可证到期时间。界面上必须显示出来，不能只显示「已授权」。</summary>
        public DateTimeOffset? ExpiresAt { get; set; }

        public static RegisterResponseDto Fail(string status, string message) =>
            new() { Status = status, Message = message };

        public bool HasFeature(string feature)
        {
            if (string.IsNullOrWhiteSpace(feature))
                return false;

            var features = Features ?? Array.Empty<string>();
            for (var i = 0; i < features.Length; i++)
            {
                if (string.Equals(features[i], feature, StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }

        public IReadOnlyList<string> FeatureList => Features ?? Array.Empty<string>();
    }
}
