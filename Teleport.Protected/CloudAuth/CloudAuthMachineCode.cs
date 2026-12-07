#nullable enable

using System;
using System.Security.Cryptography;
using System.Text;

namespace Teleport.CloudAuth
{
    /// <summary>
    /// 机器码兜底实现：只用 BCL 里绝对稳定的信息算摘要。
    ///
    /// 主路径仍是主程序集里的 WMI 硬件指纹（CPU + 系统盘 + BIOS + 主板 + UUID），
    /// 这里只是当 WMI 在玩家机器上被安全软件拦掉、拿不到硬件信息时的保底，
    /// 免得整条授权链路因为一行 WMI 查询就彻底不可用。
    ///
    /// 刻意不取网卡 MAC：换网卡 / 插拔 USB 网卡会变，白占设备名额（见指南第 2.2 节）。
    /// </summary>
    public static class CloudAuthMachineCode
    {
        public static string BuildFallback()
        {
            var raw = string.Join('|',
                Environment.MachineName,
                Environment.OSVersion.VersionString,
                Environment.ProcessorCount.ToString(),
                Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER") ?? "",
                Environment.GetEnvironmentVariable("PROCESSOR_ARCHITECTURE") ?? "");

            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(raw));
            return Convert.ToHexString(hash)[..32].ToLowerInvariant();
        }

        /// <summary>把任意字符串规整成服务端能接受的长度（上限 256）。</summary>
        public static string Normalize(string? value, int maxLength = 256)
        {
            if (string.IsNullOrWhiteSpace(value))
                return BuildFallback();

            var trimmed = value.Trim();
            return trimmed.Length <= maxLength ? trimmed : trimmed[..maxLength];
        }
    }
}
