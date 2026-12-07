#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Teleport.CloudAuth
{
    /// <summary>
    /// 授权结论的本地缓存。插件配置里只存这个扁平结构，
    /// 避免把跨程序集的复杂类型塞进 Dalamud 的配置序列化里。
    /// </summary>
    public sealed class CloudAuthSnapshot
    {
        public string Status { get; set; } = CloudAuthStatuses.Unknown;
        public string? Message { get; set; }
        public string? PlayerName { get; set; }
        public string? LicenseId { get; set; }
        public string[] Features { get; set; } = Array.Empty<string>();
        public string[] Products { get; set; } = Array.Empty<string>();
        public string CheckedAtUtc { get; set; } = "";
        public string ExpiresAtUtc { get; set; } = "";

        public DateTimeOffset? TryGetCheckedAt()
        {
            if (string.IsNullOrWhiteSpace(CheckedAtUtc))
                return null;

            return DateTimeOffset.TryParse(CheckedAtUtc, CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind, out var value)
                ? value
                : null;
        }

        public DateTimeOffset? TryGetExpiresAt()
        {
            if (string.IsNullOrWhiteSpace(ExpiresAtUtc))
                return null;

            return DateTimeOffset.TryParse(ExpiresAtUtc, CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind, out var value)
                ? value
                : null;
        }
    }

    /// <summary>
    /// 客户端授权状态机。
    ///
    /// 两条铁律（见 plugin-integration-guide.md 第 4 节）：
    /// 1. 只有服务端给了明确业务结论（ok / banned / expired / …）才覆盖状态；
    /// 2. 超时、断网只做「保持」，绝不把用户锁在门外。
    /// </summary>
    public sealed class CloudAuthState
    {
        private readonly object sync = new();

        private string status = CloudAuthStatuses.Unknown;
        private string? message;
        private string? playerName;
        private string? licenseId;
        private string[] features = Array.Empty<string>();
        private string[] products = Array.Empty<string>();
        private DateTimeOffset checkedAt = DateTimeOffset.MinValue;
        private DateTimeOffset? expiresAt;

        public string Status
        {
            get { lock (sync) return status; }
        }

        public string? Message
        {
            get { lock (sync) return message; }
        }

        public string? PlayerName
        {
            get { lock (sync) return playerName; }
        }

        public string? LicenseId
        {
            get { lock (sync) return licenseId; }
        }

        public string[] Features
        {
            get { lock (sync) return (string[])features.Clone(); }
        }

        public string[] Products
        {
            get { lock (sync) return (string[])products.Clone(); }
        }

        public DateTimeOffset CheckedAt
        {
            get { lock (sync) return checkedAt; }
        }

        /// <summary>许可证到期时间（服务端下发）。老服务端不返回时为 null。</summary>
        public DateTimeOffset? ExpiresAt
        {
            get { lock (sync) return expiresAt; }
        }

        /// <summary>剩余天数：向上取整，过期返回负数。没有到期时间时返回 null。</summary>
        public int? DaysUntilExpiry
        {
            get
            {
                DateTimeOffset? expiry;
                lock (sync) expiry = expiresAt;

                if (expiry is not { } value)
                    return null;

                return (int)Math.Ceiling((value - DateTimeOffset.Now).TotalDays);
            }
        }

        /// <summary>是否 7 天内到期（含已过期）。</summary>
        public bool IsExpiringSoon(int warningDays = 7)
        {
            var days = DaysUntilExpiry;
            return days is { } value && value <= warningDays;
        }

        public bool IsAuthenticated
        {
            get { lock (sync) return string.Equals(status, CloudAuthStatuses.Ok, StringComparison.Ordinal); }
        }

        /// <summary>危险功能一定要走这里判断，不要只看界面隐藏了按钮。</summary>
        public bool IsFeatureEnabled(string feature)
        {
            if (string.IsNullOrWhiteSpace(feature))
                return false;

            lock (sync)
            {
                if (!string.Equals(status, CloudAuthStatuses.Ok, StringComparison.Ordinal))
                    return false;

                var list = features;
                for (var i = 0; i < list.Length; i++)
                {
                    if (string.Equals(list[i], feature, StringComparison.OrdinalIgnoreCase))
                        return true;
                }

                return false;
            }
        }

        /// <summary>服务端给了明确业务结论：覆盖本地状态。</summary>
        public void Apply(RegisterResponseDto? response)
        {
            if (response is null)
                return;

            lock (sync)
            {
                status = string.IsNullOrWhiteSpace(response.Status) ? CloudAuthStatuses.Unknown : response.Status.Trim();
                message = response.Message;
                playerName = response.PlayerName;
                licenseId = response.LicenseId;
                features = response.Features ?? Array.Empty<string>();
                products = response.Products ?? Array.Empty<string>();
                expiresAt = response.ExpiresAt;
                checkedAt = DateTimeOffset.Now;
            }
        }

        /// <summary>
        /// 网络失败：如果之前从未拿到结论，记成 offline 方便界面提示；
        /// 如果之前已经 ok / banned，保持上一次的结论不动。
        /// </summary>
        public void ApplyTransientFailure(string? reason)
        {
            lock (sync)
            {
                if (string.Equals(status, CloudAuthStatuses.Unknown, StringComparison.Ordinal))
                {
                    status = CloudAuthStatuses.Offline;
                    message = reason;
                    checkedAt = DateTimeOffset.Now;
                }
                else
                {
                    // 保持原状态，只把失败原因记下来给界面显示。
                    message = reason;
                }
            }
        }

        public CloudAuthSnapshot ToSnapshot()
        {
            lock (sync)
            {
                return new CloudAuthSnapshot
                {
                    Status = status,
                    Message = message,
                    PlayerName = playerName,
                    LicenseId = licenseId,
                    Features = (string[])features.Clone(),
                    Products = (string[])products.Clone(),
                    CheckedAtUtc = checkedAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
                    ExpiresAtUtc = expiresAt?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture) ?? ""
                };
            }
        }

        /// <summary>插件启动时把上次的结论捞回来：断网重开游戏不该把人锁死。</summary>
        public void Restore(CloudAuthSnapshot? snapshot)
        {
            if (snapshot is null)
                return;

            lock (sync)
            {
                status = string.IsNullOrWhiteSpace(snapshot.Status) ? CloudAuthStatuses.Unknown : snapshot.Status.Trim();
                message = snapshot.Message;
                playerName = snapshot.PlayerName;
                licenseId = snapshot.LicenseId;
                features = snapshot.Features ?? Array.Empty<string>();
                products = snapshot.Products ?? Array.Empty<string>();
                expiresAt = snapshot.TryGetExpiresAt();
                checkedAt = snapshot.TryGetCheckedAt() ?? DateTimeOffset.MinValue;
            }
        }

        public void Reset()
        {
            lock (sync)
            {
                status = CloudAuthStatuses.Unknown;
                message = null;
                playerName = null;
                licenseId = null;
                features = Array.Empty<string>();
                products = Array.Empty<string>();
                expiresAt = null;
                checkedAt = DateTimeOffset.MinValue;
            }
        }
    }

    public static class CloudAuthStatusText
    {
        /// <summary>
        /// 不在用户界面出现的能力。诊断上报是后台侧的能力（插件本身也还没接），
        /// 列在「功能：…」里只会让用户困惑「这东西在偷偷上报什么」。
        /// 数据层仍然原样保留，只是展示时过滤掉。
        /// </summary>
        private static readonly string[] HiddenFeatures =
        {
            CloudAuthFeatures.Diagnostics
        };

        public static bool IsHiddenFeature(string? feature) =>
            !string.IsNullOrWhiteSpace(feature) &&
            HiddenFeatures.Contains(feature.Trim(), StringComparer.OrdinalIgnoreCase);

        /// <summary>面向用户的「功能」文案：过滤掉隐藏能力。</summary>
        public static string DescribeFeatures(IEnumerable<string>? features)
        {
            var visible = (features ?? Array.Empty<string>())
                .Where(feature => !string.IsNullOrWhiteSpace(feature) && !IsHiddenFeature(feature))
                .ToArray();

            return visible.Length == 0 ? "无" : string.Join("、", visible.Select(TranslateFeature));
        }

        public static string TranslateFeature(string feature)
        {
            switch (feature)
            {
                case CloudAuthFeatures.NormalTeleport:
                    return "普通传送";
                case CloudAuthFeatures.DivePacketTeleport:
                    return "潜水传送包";
                case CloudAuthFeatures.PartyTeleport:
                    return "组队传送";
                case CloudAuthFeatures.Diagnostics:
                    return "诊断上报";
                default:
                    return feature;
            }
        }

        /// <summary>到期的中文描述，界面和聊天框共用。</summary>
        public static string DescribeExpiry(DateTimeOffset? expiresAt, int? daysLeft)
        {
            if (expiresAt is not { } value)
                return "未下发到期时间";

            var text = value.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
            if (daysLeft is not { } days)
                return text;

            if (days < 0)
                return $"{text}（已过期 {-days} 天）";
            if (days == 0)
                return $"{text}（今天到期）";
            if (days == 1)
                return $"{text}（明天到期）";

            return $"{text}（剩余 {days} 天）";
        }

        /// <summary>把 status 翻成界面上能看懂的中文。</summary>
        public static string Describe(string? status)
        {
            switch (status)
            {
                case CloudAuthStatuses.Ok:
                    return "已授权";
                case CloudAuthStatuses.Banned:
                    return "已被封禁";
                case CloudAuthStatuses.Expired:
                    return "许可证已过期";
                case CloudAuthStatuses.Suspended:
                    return "许可证已停用";
                case CloudAuthStatuses.Revoked:
                    return "许可证已吊销";
                case CloudAuthStatuses.DeviceLimitExceeded:
                    return "设备数量超限";
                case CloudAuthStatuses.RegistrationDisabled:
                    return "服务端未开放自动注册";
                case CloudAuthStatuses.UnknownProduct:
                    return "插件标识不匹配";
                case CloudAuthStatuses.InvalidRequest:
                    return "请求参数不合法";
                case CloudAuthStatuses.InvalidLicense:
                    return "许可证记录不存在";
                case CloudAuthStatuses.Timeout:
                    return "连接超时（保持上次状态）";
                case CloudAuthStatuses.Offline:
                    return "离线（保持上次状态）";
                default:
                    return "尚未校验";
            }
        }
    }
}
