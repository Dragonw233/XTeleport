using Dalamud.Configuration;
using Dalamud.Plugin;
using System;
using System.Collections.Generic;
using System.Numerics;

namespace Teleport
{
    [Serializable]
    public class Configuration : IPluginConfiguration
    {
        public int Version { get; set; } = 0;
        public Vector3 EasyTP { get; set; } = new Vector3(0, 0, 0);
        public uint EasyTPMap { get; set; } = 0;
        public string LocalActivation { get; set; } = "";
        public string LocalActivationPro { get; set; } = "";

        // 旧版手动发码（码1/码2）默认停用：功能由云授权的 features 决定。
        // 只有显式打开这个开关，本地激活码才重新参与判定（用于保留旧渠道时）。
        public bool LegacyLocalActivationEnabled { get; set; } = false;

        // ── 云授权（POST /v1/register 自动注册）────────────────────────────
        // installationId 只在第一次启动时生成一次，之后永久固定。
        // 每次启动都重新生成会被服务端当成新机器，几次就占满设备名额。
        public string InstallationId { get; set; } = "";
        public bool CloudAuthEnabled { get; set; } = true;

        // 上一次的服务端结论，用于断网/重启后保持可用（绝不能把「断网」当「被封」）。
        public string CloudAuthStatus { get; set; } = "";
        public string CloudAuthMessage { get; set; } = "";
        public string CloudAuthPlayerName { get; set; } = "";
        public string CloudAuthLicenseId { get; set; } = "";
        public string[] CloudAuthFeatures { get; set; } = Array.Empty<string>();
        public string CloudAuthCheckedAtUtc { get; set; } = "";
        public string CloudAuthExpiresAtUtc { get; set; } = "";

        // ── 遥控房间（多人联动传送）──────────────────────────────────────────
        // 遥控功能位（RemoteControl）默认不发放，由管理员在后台按许可证勾选；
        // 这里只存玩家自己的使用偏好，存不了任何能绕过服务器判定的东西。
        public string RoomLastCode { get; set; } = "";
        public bool RoomFollowPreferred { get; set; } = false;
        public bool RoomChatTriggerEnabled { get; set; } = true;
        public string RoomChatTriggerKeyword { get; set; } = "!xtp gather";
        // 传送列表
        public List<TPList> TPLists { get; set; } = new List<TPList>();
        // 解析聊天
        public bool UseFPT { get; set; } = false;
        public bool UseTeleport { get; set; } = false;
        public bool UseCommand { get; set; } = false;
        public bool ExeAllCommand { get; set; } = false;
        public bool UseQuickTp { get; set; } = false;
        public bool UseDivePacketTpInQuickWindow { get; set; } = false;
        public float QuickTpOffsetDistance { get; set; } = 5f;
        public bool DiveTpTerritoriesInitialized { get; set; } = false;
        public HashSet<uint> DiveTpTerritories { get; set; } = new();
        public HashSet<uint> DiveTpDefaultTerritoriesSnapshot { get; set; } = new();
        public bool UseSkillSpeed { get; set; } = false;
        public bool UseSpellSpeed { get; set; } = false;
        public ushort SkillSpeed { get; set; } = 400;
        public ushort SpellSpeed { get; set; } = 400;
        public double SpeedRefreshInterval { get; set; } = 0.5;
        public bool HideXYZ { get; set; } = true;
        public int XCountThreshold { get; set; } = 0;
        public string XCountWhitelist { get; set; } = "";
        public bool IgnoreUnsafePlayersForTP { get; set; } = false;
        public bool ShowPartyListTeleportButtons { get; set; } = false;
        public bool PartyListTeleportButtonsOnLeft { get; set; } = true;
        public float PartyListTeleportButtonWidth { get; set; } = 30f;
        public float PartyListTeleportRowHeight { get; set; } = 45f;
        public float PartyListTeleportXOffset { get; set; } = 6f;
        public float PartyListTeleportYOffset { get; set; } = 0f;

        // 遁地位移相关
        public bool UseUndergroundMove { get; set; } = false;
        public bool UseCtrlWToMove { get; set; } = false;
        public float UnderMoveSpeedRatio { get; set; } = 1.0f;
        // 快速遁地
        public bool UseQuickDive { get; set; } = false;
        // 快速升天
        public bool UseQuickFly { get; set; } = false;
        // 快速转身
        public bool UseQuickFace { get; set; } = false;
        // 接受AETP指令
        public bool RecvAeTpCmd { get; set; } = false;
        // 安全模式
        public bool SafeMode { get; set; } = true;
        // 触发器
        public bool EnableTrigger { get; set; } = false;
        public List<IftttTrigger> IftttTriggers { get; set; } = new List<IftttTrigger>();

        [NonSerialized]
        private IDalamudPluginInterface? PluginInterface;

        public void Initialize(IDalamudPluginInterface pluginInterface) => PluginInterface = pluginInterface;

        public void Save() => PluginInterface!.SavePluginConfig(this);
    }
}
