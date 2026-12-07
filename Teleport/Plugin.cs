using Dalamud.Game.ClientState.Keys;
using Dalamud.Game.Chat;
using Dalamud.Game.Command;
using Dalamud.Game.Text;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Dalamud.Interface.Windowing;
using Dalamud.Logging;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using ECommons;
using ECommons.Automation;
using ECommons.DalamudServices;
using Dalamud.Bindings.ImGui;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Timers;
using ECommons.Logging;
using Lumina.Excel.Sheets;
using Dalamud.Utility;
using Teleport.CloudAuth;
using Teleport.Windows;

namespace Teleport
{
    public sealed class Plugin : IDalamudPlugin
    {
        public string Name => "Teleport";

        #region 命令和帮助

        // 打开主页面
        private const string OpenMainWindow = "/tpmain";

        // 打开设置页面
        private const string OpenConfigWindow = "/tpconfig";

        // 打开快捷传送面板
        private const string OpenQuickTeleportPanel = "/tpquick";

        // 快捷传送面板功能
        private const string TP2Flag = "/tpflag";
        private const string TPOffset = "/tpoffset";
        private const string TP2SavedPoint = "/tppoint";
        private const string TP2MapMarker = "/tpmarker";
        private const string TP2QuestMarker = "/tpquest";
        private const string TP2Ground = "/tpground";
        private const string TPBack = "/tpback";
        private const string TPAbort = "/tpabort";

        // 使用潜水发包 TP 传送自己到 x y z
        private const string TPDive = "/tpdive";

        // 传送自己到x y z，并且验证地图id
        private const string TPMeSafe = "/stp";

        // 传送自己到x y z，并且验证地图id，这种方式参数输入的顺序是x z y
        private const string TPMeSafeXZY = "/stp2";

        // 传送自己到x y z，不验证地图id
        private const string TPMeUnsafe = "/ftp";

        // 将选中目标传送到指定位置
        private const string TPTarget = "/ftptar";

        // 将选中目标传送到自己面前
        private const string TPTargetToMe = "/ftptome";

        // 将自身传送到选中目标
        private const string TPMeToTarget = "/ftptotar";

        // 传送自己到相同高度的地方
        private const string TP2XY = "/ftp2";

        // 传送自己到指定小队成员
        private const string TP2PartyMember = "/ftp2p";

        // 传送到鼠标位置
        private const string TP2Mouse = "/ftp2mo";

        // 改变移动速度
        private const string ChangeSpeed = "/tpspeed";

        // 保存当前位置
        private const string SavePosition = "/tpsave";

        // 传送到保存的位置
        private const string LoadPosition = "/tpload";

        // 传送到标点
        private const string TP2Mark = "/tp2mk";

        // 保存当前位置到列表
        private const string SavePositionToList = "/tpsave2list";

        // 保存鼠标位置到传送列表
        private const string SaveMouseToList = "/tpsave2listmo";

        // 改变自身面向
        private const string SetRot = "/xrot";

        // 在Y轴移动
        private const string MoveY = "/tpy";

        // 按面向tp
        private const string TPFace = "/tpface";

        // 超级防击退
        private const string RealAntiKick = "/xtpantikick";

        // 不位移
        private const string ActionNoMove = "/xtpnomove";

        // 自由移动
        private const string FreeMove = "/xtpfreemove";

        // 云授权：刷新 / 查看状态
        private const string CloudAuthCommand = "/tpauth";

        // 遥控房间（多人联动传送）。命令名只在 RoomController 里定义一次，
        // 窗口里的复制按钮也从那里取，避免出现「复制的命令和真实命令不一致」。
        private const string RoomCommand = RoomController.CommandName;

        // 储存命令和帮助
        internal Dictionary<string, string> CommandsDictionary = new()
        {
            { OpenMainWindow, "打开主页面" },
            { OpenConfigWindow, "打开设置页面" },
            { OpenQuickTeleportPanel, "格式：/tpquick [pos|list|map|quest|target|commands]，开关快捷传送面板或直接打开指定页面" },
            { TP2Flag, "传送到当前地图旗标，距离超过10米时默认使用潜水发包TP（需要码2）" },
            { TPOffset, "格式：/tpoffset <x|y|z> <距离>，按世界坐标轴相对移动，距离可为负数" },
            { TP2SavedPoint, "格式：/tppoint <序号|名称>，传送到当前地图列表中的收藏点" },
            { TP2MapMarker, "格式：/tpmarker <序号|名称>，传送到扫描出的地图标记" },
            { TP2QuestMarker, "格式：/tpquest <序号|名称>，传送到扫描出的任务目标并尝试交互；输入 0 直接处理最近任务对象" },
            { TP2Ground, "传送到当前位置最近的垂直碰撞面，用于贴近地面" },
            { TPBack, "返回快捷传送面板记录的上一个位置" },
            { TPAbort, "取消快捷传送面板中正在执行的任务传送、交互与 vnavmesh 寻路" },
            { TPDive, "格式：/tpdive x y z，使用潜水发包TP传送到指定坐标，需要码2" },
            { TPMeSafe, "格式：/stp x y z id，将自己传送到指定坐标，只有当前地图id与输入相同时才会进行传送" },
            { TPMeSafeXZY, "格式：/stp2 x z y id，将自己传送到指定坐标，只有当前地图id与输入相同时才会进行传送，这个命令是为了兼容fpt的坐标格式" },
            { TPMeUnsafe, "格式：/ftp x y z，强制将自己传送到指定坐标，不验证地图id" },
            { TPTarget, "格式：/ftptar x y z，将选中目标传送到指定坐标" },
            { TPTargetToMe, "将选中目标传送到自身坐标" },
            { TPMeToTarget, "将自身传送到选中目标的坐标" },
            { TP2XY, "格式：/ftp2 x z，将自身传送到指定二维坐标（在ff14中，y为高度轴）" },
            { TP2PartyMember, "格式：/ftp2p 2-8，将自身传送到指定小队成员身边，1是你自己" },
            { TP2Mouse, "传送到鼠标位置" },
            { ChangeSpeed, "格式：/tpspeed 0.1-10，改变移动速度，1为正常速度，0.5为正常速度的一半，2为正常速度的两倍，不在0.1-10区间内的值会报错" },
            { SavePosition, "保存当前位置和地图id" },
            { LoadPosition, "传送到保存的位置" },
            { TP2Mark, "格式：/tp2mk <mk>，将自身传送到场地标点，<mk>可以为A B C D 1 2 3 4，标点不存在或者输入错误会报错" },
            { SavePositionToList, "保存当前位置到传送列表" },
            { SaveMouseToList, "保存鼠标位置到传送列表" },
            { SetRot, "格式：/xrot -180~180，改变面向，详见主界面中“面向调整”部分。" },
            { MoveY, "格式：/tpy y轴移动距离，用于飞天遁地，比如“/tpy -2.3”，就是在当前坐标的基础上，移动到y轴坐标-2.3米的地方" },
            { TPFace, "格式：/tpface 0~360 传送距离，基于面向的传送，详见主界面中“面向调整”部分" },
            { RealAntiKick, $"格式：{RealAntiKick} on/off，需要码2，真正防击退，不许短时间内连续开关，否则后果自负" },
            { ActionNoMove, $"格式：{ActionNoMove} on/off，需要码2，技能不位移，不许短时间内连续开关，否则后果自负" },
            { FreeMove, $"格式：{FreeMove} on/off，需要码2，无视墙体地形等自由移动，用于遁地，不许短时间内连续开关，否则后果自负" },
            { CloudAuthCommand, "格式：/tpauth [refresh|status]，向授权服务器上报一次（自动注册 / 心跳）或查看当前授权状态" },
            { RoomCommand, "格式：/tproom [create 密码 [名称]|join 房号 密码|invite|gather|follow on/off|stop|leave|close|status]，遥控房间（多人联动传送），需要后台发放 RemoteControl 功能位" }
        };

        #endregion

        internal static Configuration Configuration { get; set; }
        internal WindowSystem WindowSystem = new("Teleport");

        // 遥控房间（多人联动传送）：房主发指令，成员各自轮询执行。
        internal RoomController Rooms { get; init; }
        private RoomWindow RoomWindow { get; init; }

        private ConfigWindow ConfigWindow { get; init; }

        private MainWindow MainWindow { get; init; }
        private XCountWindow XCountWindow { get; init; }

        private QuickTPWindow QuickTPWindow { get; init; }
        private QuickTPFloatingWindow QuickTPFloatingWindow { get; init; }
        private PartyListTeleportOverlay PartyListTeleportOverlay { get; init; }

        // 判断地图
        private int _mapIndex = -1;

        internal delegate void MapChangeHandler(int newMap);

        private event MapChangeHandler mapChange;

        internal int MapIndex
        {
            get => _mapIndex;
            set
            {
                if (_mapIndex == value)
                    return;
                if (value != -1)
                {
                    mapChange?.Invoke(value);
                }

                _mapIndex = value;
            }
        }

        // 硬件id
        public static string MacId = MachineCodeGenerator.GenerateMachineCode();

        // WMI 在部分机器上会被安全软件拦掉（抛「Unable to fetch hardware information」）。
        // 这里不能让它把整个 Plugin 类型的静态构造炸掉——否则插件直接加载失败。
        // 拿不到就返回空串：旧激活码自然是未激活，云授权那边会退回 CloudAuthMachineCode 的兜底机器码。
        public static string MacIdV2 = BuildMachineCodeV2Safe();

        private static string BuildMachineCodeV2Safe()
        {
            try
            {
                return MachineCodeGenerator.GenerateMachineCodeV2();
            }
            catch (Exception ex)
            {
                try
                {
                    PluginLog.Warning($"[XTeleport] 读取硬件指纹失败，将使用兜底机器码：{ex.Message}");
                }
                catch
                {
                    // 日志系统还没就绪时不允许再抛。
                }

                return string.Empty;
            }
        }

        private static bool enable = false;
        private static bool enablePro = false;
        private static bool nekoVerify = false;

        #region 云授权（/v1/register）

        private static string? machineFingerprint;
        private static DateTime lastCloudAuthAttemptUtc = DateTime.MinValue;
        private static string lastCloudAuthCharacter = "";
        private static int cloudAuthBusy;

        /// <summary>
        /// 上报给服务端的机器码。优先用 WMI 硬件指纹（MacIdV2），
        /// 被安全软件拦住时退回到纯 BCL 摘要，保证授权链路不会因为一次 WMI 失败整条断掉。
        /// </summary>
        internal static string MachineFingerprint
        {
            get
            {
                if (machineFingerprint != null)
                    return machineFingerprint;

                try
                {
                    machineFingerprint = CloudAuthMachineCode.Normalize(MacIdV2);
                }
                catch (Exception ex)
                {
                    PluginLog.Warning($"[XTeleport][云授权] 读取硬件指纹失败，改用兜底机器码：{ex.Message}");
                    machineFingerprint = CloudAuthMachineCode.BuildFallback();
                }

                return machineFingerprint;
            }
        }

        internal static bool CloudAuthBusy => Volatile.Read(ref cloudAuthBusy) != 0;

        #endregion

        internal static RepeatedTask SpeedTesk;

        // 速度倍数
        public static float Speed;

        // 位移相关hook
        internal static bool AntiKick = false;

        internal static bool NoMove = false;
        internal static bool HackWalk = false;
        internal static bool HackFly = false;
        internal static bool HackSpeed = false;
        internal static bool IgnoreDistance = false;
        internal static bool LockY = false;

        // 咏速相关
        internal static float SwingReduce = 0;

        internal static bool AntiKickWarning = false;

        #region REGEX

        // 正则匹配坐标，带id
        private Regex posRegexWithID =
            new(
                @"\s*(?<x>-?\d+(\.\d+)?) \s*(?<y>-?\d+(\.\d+)?) \s*(?<z>-?\d+(\.\d+)?) \s*(?<id>\d+)\s*");

        // 正则匹配坐标，不带id
        private Regex posRegex =
            new(@"\s*(?<x>-?\d+(\.\d+)?) \s*(?<y>-?\d+(\.\d+)?) \s*(?<z>-?\d+(\.\d+)?)\s*");

        // 正则匹配二维坐标
        private Regex pos2Regex =
            new(@"\s*(?<x>-?\d+(\.\d+)?) \s*(?<z>-?\d+(\.\d+)?)\s*");

        #endregion

        public Plugin(IDalamudPluginInterface pluginInterface)
        {
            // 初始化
            ECommonsMain.Init(pluginInterface, this, [Module.DalamudReflector, Module.ObjectFunctions]);
            Speed = 1;
            Configuration = Svc.PluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
            Configuration.Initialize(Svc.PluginInterface);
            EnsureInstallationId();
            DiveTpTerritoryHelper.EnsureInitialized();
            PluginLog.Log($"当前硬件id为：{MacId}");
            ConfigWindow = new ConfigWindow(this);
            MainWindow = new MainWindow(this);
            XCountWindow = new XCountWindow();
            QuickTPWindow = new QuickTPWindow(this);
            QuickTPFloatingWindow = new QuickTPFloatingWindow(QuickTPWindow);
            PartyListTeleportOverlay = new PartyListTeleportOverlay();
            Rooms = new RoomController();
            RoomWindow = new RoomWindow(Rooms);
            WindowSystem.AddWindow(ConfigWindow);
            WindowSystem.AddWindow(MainWindow);
            WindowSystem.AddWindow(XCountWindow);
            WindowSystem.AddWindow(QuickTPWindow);
            WindowSystem.AddWindow(QuickTPFloatingWindow);
            WindowSystem.AddWindow(RoomWindow);
            foreach (var (command, helpMessage) in CommandsDictionary)
            {
                Svc.Commands.AddHandler(command, new CommandInfo(OnCommand)
                {
                    HelpMessage = helpMessage
                });
            }

            // 初始化ZoneInfo
            ZoneInfoHandler.Init();
            CheckActivation();
            CheckActivationPro();
            CheckNekoVerifier();
            InitCloudAuth();
            Svc.ClientState.Login += OnCloudAuthLogin;
            Svc.PluginInterface.UiBuilder.Draw += DrawUI;
            Svc.PluginInterface.UiBuilder.OpenConfigUi += DrawConfigUI;
            Svc.Chat.ChatMessage += OnChatMessage;
            Svc.Chat.ChatMessage += OnTriChatMessage;
            Svc.Framework.Update += onUpdate;
            SpeedTesk = new RepeatedTask(Configuration.SpeedRefreshInterval);
            SpeedTesk._timer.Elapsed += RefreshSpeed;
            SpeedTesk.Start();
            StaticUtils.RefreshPtr();
            // 地图改变触发事件
            updateStatus();
            Svc.Framework.Update += underGroundMove;
            Svc.Framework.Update += quickFace;
        }

        private void CheckNekoVerifier(object? sender, EventArgs e)
        {
            CheckNekoVerifier();
        }

        #region 云授权（按 XTeleport.CloudAuth/docs/plugin-integration-guide.md）

        /// <summary>
        /// installationId 只在第一次启动时生成一次，之后永久固定（指南第 1 节，最容易写错的地方）。
        /// </summary>
        private static void EnsureInstallationId()
        {
            if (!string.IsNullOrWhiteSpace(Configuration.InstallationId))
            {
                Configuration.InstallationId = Configuration.InstallationId.Trim();
                return;
            }

            Configuration.InstallationId = Guid.NewGuid().ToString("D");
            Configuration.Save();
            PluginLog.Log($"[XTeleport][云授权] 首次生成 installationId：{Configuration.InstallationId}");
        }

        private void InitCloudAuth()
        {
            CloudAuthGate.Initialize(
                BuildCloudAuthContext,
                OnCloudAuthStateChanged,
                new CloudAuthSnapshot
                {
                    Status = Configuration.CloudAuthStatus,
                    Message = Configuration.CloudAuthMessage,
                    PlayerName = Configuration.CloudAuthPlayerName,
                    LicenseId = Configuration.CloudAuthLicenseId,
                    Features = Configuration.CloudAuthFeatures ?? Array.Empty<string>(),
                    Products = Array.Empty<string>(),
                    CheckedAtUtc = Configuration.CloudAuthCheckedAtUtc,
                    ExpiresAtUtc = Configuration.CloudAuthExpiresAtUtc
                });

            // 玩家可能在插件加载前就已经登录，所以两个入口都要覆盖（指南 3.1）。
            // 注意：这里绝不能同步等 HTTP，否则会卡住插件加载。
            if (Svc.ClientState.IsLoggedIn)
                _ = RefreshCloudAuthAsync("插件加载");
        }

        private static CloudAuthContext? BuildCloudAuthContext()
        {
            if (Configuration is null || !Configuration.CloudAuthEnabled)
                return null;

            // 服务地址 / productKey 封在 Teleport.Protected 里，主程序集不接触。
            return CloudAuthGate.BuildContext(
                Configuration.InstallationId,
                MachineFingerprint,
                BuildGameAccount());
        }

        /// <summary>角色名 + 家庭服务器。跨服时用 HomeWorld，同一个人不会变成两条记录。</summary>
        /// <summary>
        /// 遥控房间用：当前所在服务器。
        ///
        /// 和 BuildGameAccount 的区别在于「跨界」：FF14 跨服组队时，
        /// 玩家的 HomeWorld 还是自己家服，但人已经在对方服务器了。
        /// 房间是「现在在一起」，必须看 CurrentWorld；用 HomeWorld 会永远报「不在同一个服务器」。
        /// 云授权那边继续用 HomeWorld —— 同一个人跨服不该变成两条许可证。
        /// </summary>
        internal static GameAccountDto? BuildCurrentAccount()
        {
            var player = StaticUtils.LocalPlayer;
            if (player is null)
                return null;

            try
            {
                var worldId = (int)player.CurrentWorld.RowId;
                if (worldId <= 0)
                    worldId = (int)player.HomeWorld.RowId;

                return new GameAccountDto
                {
                    CharacterName = player.Name.TextValue,
                    WorldId = worldId > 0 ? worldId : null,
                    TerritoryId = (int)Svc.ClientState.TerritoryType
                };
            }
            catch (Exception ex)
            {
                PluginLog.Warning($"[XTeleport][遥控] 读取当前服务器失败：{ex.Message}");
                return null;
            }
        }

        internal static GameAccountDto? BuildGameAccount()
        {
            var player = StaticUtils.LocalPlayer;
            if (player is null)
                return null;   // 还没进角色：这一趟先不带，心跳会补上

            try
            {
                var worldId = (int)player.HomeWorld.RowId;

                string? worldName = null;
                try
                {
                    worldName = Svc.Data.GetExcelSheet<World>().GetRow((uint)worldId).Name.ToString();
                }
                catch (Exception ex)
                {
                    // 服务器名只是给后台看的，取不到不影响授权判定。
                    PluginLog.Debug($"[XTeleport][云授权] 取服务器名失败：{ex.Message}");
                }

                return new GameAccountDto
                {
                    CharacterName = player.Name.TextValue,
                    WorldId = worldId > 0 ? worldId : null,
                    WorldName = string.IsNullOrWhiteSpace(worldName) ? null : worldName,
                    TerritoryId = (int)Svc.ClientState.TerritoryType
                };
            }
            catch (Exception ex)
            {
                PluginLog.Warning($"[XTeleport][云授权] 读取角色信息失败：{ex.Message}");
                return null;
            }
        }

        private static void OnCloudAuthStateChanged(CloudAuthState state)
        {
            var snapshot = state.ToSnapshot();
            Configuration.CloudAuthStatus = snapshot.Status;
            Configuration.CloudAuthMessage = snapshot.Message ?? "";
            Configuration.CloudAuthPlayerName = snapshot.PlayerName ?? "";
            Configuration.CloudAuthLicenseId = snapshot.LicenseId ?? "";
            Configuration.CloudAuthFeatures = snapshot.Features ?? Array.Empty<string>();
            Configuration.CloudAuthCheckedAtUtc = snapshot.CheckedAtUtc;
            Configuration.CloudAuthExpiresAtUtc = snapshot.ExpiresAtUtc;
            Configuration.Save();
        }

        private void OnCloudAuthLogin()
        {
            // 刚从外面进来时角色数据可能还没就绪，稍微等一下再上报。
            _ = Task.Delay(3000).ContinueWith(_ => RefreshCloudAuthAsync("玩家登录"));
        }

        /// <summary>向 /v1/register 上报一次。插件里的刷新按钮、命令、心跳都走这里。</summary>
        internal static async Task<RegisterResponseDto> RefreshCloudAuthAsync(string reason, bool notifyInChat = false)
        {
            if (Configuration is null || !Configuration.CloudAuthEnabled)
                return RegisterResponseDto.Fail(CloudAuthStatuses.Unknown, "云授权已关闭。");

            if (Interlocked.Exchange(ref cloudAuthBusy, 1) == 1)
                return RegisterResponseDto.Fail("busy", "已有一次授权刷新在进行中。");

            lastCloudAuthAttemptUtc = DateTime.UtcNow;
            try
            {
                if (notifyInChat)
                    Svc.Chat.Print($"[XTeleport] 正在向授权服务器上报（{reason}）…");

                var result = await CloudAuthGate.RefreshAsync().ConfigureAwait(false);
                var state = CloudAuthGate.State;

                if (result.Status == CloudAuthStatuses.Ok)
                {
                    var expiry = CloudAuthGate.DescribeExpiry();
                    var message = $"[XTeleport] 认证成功：{state.PlayerName ?? "<未知角色>"}｜功能：{CloudAuthGate.DescribeFeatures()}｜到期：{expiry}";
                    if (notifyInChat) Svc.Chat.Print(message);
                    else PluginLog.Log(message);

                    if (CloudAuthGate.IsExpiringSoon())
                        Svc.Chat.PrintError($"[XTeleport] 许可证即将到期，请及时续期：{expiry}");
                }
                else if (result.Status == CloudAuthStatuses.Banned)
                {
                    Svc.Chat.PrintError($"[XTeleport] 已被限制：{result.Message}");
                }
                else if (CloudAuthStatuses.IsTerminal(result.Status))
                {
                    var message = $"[XTeleport] 授权失败（{CloudAuthStatusText.Describe(result.Status)}）：{result.Message}";
                    if (notifyInChat) Svc.Chat.PrintError(message);
                    else PluginLog.Warning(message);
                }
                else
                {
                    // 超时 / 断网：保持上一次结论，绝不能说成「被封」。
                    var kept = CloudAuthStatusText.Describe(state.Status);
                    PluginLog.Warning($"[XTeleport] 授权服务暂不可用：{result.Message}（保持上一次状态：{kept}）");
                    if (notifyInChat)
                        Svc.Chat.PrintError($"[XTeleport] 连不上授权服务器，已保持上次状态：{kept}");
                }

                return result;
            }
            catch (Exception ex)
            {
                PluginLog.Error($"[XTeleport][云授权] 刷新失败：{ex}");
                return RegisterResponseDto.Fail(CloudAuthStatuses.Offline, ex.Message);
            }
            finally
            {
                Interlocked.Exchange(ref cloudAuthBusy, 0);
            }
        }

        /// <summary>心跳 + 换角色重报。框架线程里每帧调用，只做节流判断，不发请求。</summary>
        private static void TickCloudAuth()
        {
            if (Configuration is null || !Configuration.CloudAuthEnabled)
                return;

            var currentCharacter = StaticUtils.LocalPlayer?.Name.TextValue ?? "";
            if (string.IsNullOrEmpty(currentCharacter))
                return;

            var interval = TimeSpan.FromMinutes(CloudAuthGate.HeartbeatMinutes);
            var sinceLast = DateTime.UtcNow - lastCloudAuthAttemptUtc;

            if (sinceLast < interval)
            {
                // 同一次在线期间换了角色：尽快重报一次，免得沿用上一个角色的 features。
                if (string.Equals(currentCharacter, lastCloudAuthCharacter, StringComparison.Ordinal))
                    return;

                if (sinceLast < TimeSpan.FromSeconds(60))
                    return;
            }

            lastCloudAuthCharacter = currentCharacter;
            _ = RefreshCloudAuthAsync("心跳");
        }

        /// <summary>
        /// 打开自助验证页面：先把「角色名 + 服务器 + 机器码后 8 位」换成 6 位验证码，
        /// 再带着 code 参数打开浏览器 —— 玩家在网页上不用手填任何东西。
        /// </summary>
        internal static async Task OpenVerifyPageAsync()
        {
            var account = BuildGameAccount();
            if (account is null || account.WorldId is null || string.IsNullOrWhiteSpace(account.CharacterName))
            {
                Svc.Chat.PrintError("[XTeleport] 还没读到角色信息，先进游戏再点这个按钮。");
                return;
            }

            var result = await CloudAuthGate.RequestSelfCodeAsync(
                account.CharacterName, account.WorldId.Value, MachineFingerprint).ConfigureAwait(false);

            var url = CloudAuthGate.VerifyUrl;
            if (result.HasCode)
            {
                url = $"{url}?code={Uri.EscapeDataString(result.Code!)}";
                Svc.Chat.Print($"[XTeleport] 已打开验证页面，验证码 {result.Code}；在网页上点一次「验证并登记」即可。");
            }
            else
            {
                if (!string.IsNullOrWhiteSpace(result.Message))
                    Svc.Chat.PrintError($"[XTeleport] 生成验证码失败：{result.Message}");
                Svc.Chat.Print("[XTeleport] 已打开验证页面，请手动填写角色名 / 服务器 ID / 机器码后 8 位。");
            }

            Util.OpenLink(url);
        }

        internal static void PrintCloudAuthStatus()
        {
            var state = CloudAuthGate.State;
            Svc.Chat.Print($"[XTeleport] 云授权：{CloudAuthStatusText.Describe(state.Status)}" +
                           (state.IsAuthenticated ? $"｜角色：{state.PlayerName ?? "<未知>"}" : ""));

            if (state.IsAuthenticated)
                Svc.Chat.Print($"[XTeleport] 功能：{CloudAuthGate.DescribeFeatures()}");

            if (state.ExpiresAt is not null)
            {
                Svc.Chat.Print($"[XTeleport] 许可证到期：{CloudAuthGate.DescribeExpiry()}");
            }
            else if (state.IsAuthenticated)
            {
                Svc.Chat.Print("[XTeleport] 许可证到期：服务端未下发到期时间");
            }

            if (state.CheckedAt > DateTimeOffset.MinValue)
                Svc.Chat.Print($"[XTeleport] 最后校验：{state.CheckedAt:yyyy-MM-dd HH:mm:ss}");

            if (!string.IsNullOrWhiteSpace(state.Message))
                Svc.Chat.Print($"[XTeleport] 服务端说明：{state.Message}");

            if (Configuration is not null)
            {
                Svc.Chat.Print($"[XTeleport] 旧版激活码：" +
                               (Configuration.LegacyLocalActivationEnabled
                                   ? "已启用（与云端 features 并存）"
                                   : "已停用（功能只由云端 features 决定）"));
            }
        }

        #endregion

        #region 使用/echo触发的功能

        // 解析Teleport中的命令
        private void processCommand(string input)
        {
            foreach (var command in CommandsDictionary.Keys)
            {
                var cmdCut = command.Replace("/", "");
                if (input.Contains(cmdCut))
                {
                    var args = input[(input.IndexOf(cmdCut) + cmdCut.Length)..].Trim();
                    OnCommand(command, args);

                    break;
                }
            }
        }

        // 解析命令，/e @CMD contents
        private void processEchoCommand(string input)
        {
            var args = input[(input.IndexOf("@CMD") + 4)..].Trim();
            if (Configuration.ExeAllCommand)
            {
                Chat.SendMessage(args);
            }
            else
            {
                Svc.Commands.ProcessCommand(args);
            }
        }

        // FPT格式的正则
        private Regex fptRegex =
            new(@"@tp set \s*(?<x>-?\d+(\.\d+)?) \s*(?<z>-?\d+(\.\d+)?) \s*(?<y>-?\d+(\.\d+)?)\s*");

        // AE格式的正则
        private Regex aeRegex =
            new(@"^commandtp\sID:(.*?)\sX:(.*?)\sY:(.*?)\sZ:(.*?)$");

        // 解析FPT格式的命令
        private void processFPT(string input)
        {
            var match = fptRegex.Match(input);
            if (match.Success)
            {
                var x = float.Parse(match.Groups["x"].Value);
                var z = float.Parse(match.Groups["z"].Value);
                var y = float.Parse(match.Groups["y"].Value);
                StaticUtils.TeleportMe(x, y, z);
            }
        }

        // 解析AE格式的命令
        private void processAE(string input)
        {
            var match = aeRegex.Match(input);
            if (match.Success)
            {
                string valueOfID = match.Groups[1].Value;
                string valueOfX = match.Groups[2].Value;
                string valueOfY = match.Groups[3].Value;
                string valueOfZ = match.Groups[4].Value;

                if (valueOfID.Equals(StaticUtils.LocalContentId.ToString()))
                {
                    var pos = new Vector3(float.Parse(valueOfX), float.Parse(valueOfY), float.Parse(valueOfZ));
                    StaticUtils.TeleportMe(pos);
                }
            }
        }

        private void OnTriChatMessage(IHandleableChatMessage message)
        {
            // 如果没有设置任何触发器，或者消息为空，则直接返回，提高效率
            if (!Configuration.EnableTrigger || !Configuration.IftttTriggers.Any())
            {
                return;
            }

            string messageText = message.Message.TextValue;
            if (string.IsNullOrEmpty(messageText))
            {
                return;
            }

            // 遍历所有触发器
            foreach (var trigger in Configuration.IftttTriggers)
            {
                // 检查触发器是否启用，以及消息类型是否匹配
                if (!trigger.IsEnabled || trigger.ChatType != message.LogKind)
                {
                    continue;
                }

                // 检查正则表达式和命令是否为空
                if (string.IsNullOrEmpty(trigger.RegexPattern) || string.IsNullOrEmpty(trigger.CommandToExecute))
                {
                    continue;
                }

                try
                {
                    // 进行正则匹配
                    var match = Regex.Match(messageText, trigger.RegexPattern);
                    if (match.Success)
                    {
                        // 步骤 3: 执行命令
                        // 格式化命令，允许使用 {0}, {1}... 来引用正则捕获组
                        // {0} 是整个匹配的字符串
                        var groups = match.Groups.Cast<Group>().Select(g => g.Value).ToArray();
                        string formattedCommand = string.Format(trigger.CommandToExecute, groups);

                        Chat.SendMessage(formattedCommand);
                    }
                }
                catch (RegexMatchTimeoutException)
                {
                    PluginLog.Warning($"IFTTT Regex timed out for pattern: {trigger.RegexPattern}");
                }
                catch (Exception ex)
                {
                    PluginLog.Error($"Error processing IFTTT trigger with pattern: {trigger.RegexPattern}");
                }
            }
        }

        private void OnChatMessage(IHandleableChatMessage message)
        {
            if (StaticUtils.LocalPlayer == null)
                return;

            // 遥控房间：房主在任意频道发 !xtp gather 就让全房间集合（方便塞进游戏宏）。
            // 只认房主自己发的，路人喊话不会触发任何人的传送。
            if (Configuration.RoomChatTriggerEnabled && Rooms.InRoom && Rooms.IsOwner)
            {
                foreach (var payload in message.Message.Payloads)
                {
                    if (payload is not TextPayload triggerPayload)
                        continue;

                    if (string.Equals(
                            triggerPayload.Text.Trim(),
                            Configuration.RoomChatTriggerKeyword,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        _ = ReportRoomActionAsync(Rooms.SendGatherAsync());
                        break;
                    }
                }
            }

            // 解析小队频道
            if (Configuration.RecvAeTpCmd && message.LogKind == XivChatType.Party)
            {
                foreach (var payload in message.Message.Payloads)
                {
                    if (payload is TextPayload textPayload)
                    {
                        processAE(textPayload.Text);
                    }
                }
            }

            // 仅解析echo频道
            if (message.LogKind != XivChatType.Echo)
                return;
            if (Configuration.UseTeleport | Configuration.UseFPT)
            {
                foreach (var payload in message.Message.Payloads)
                {
                    if (payload is TextPayload textPayload)
                    {
                        if (Configuration.UseTeleport)
                        {
                            if (textPayload.Text.Contains("@XTP"))
                            {
                                processCommand(textPayload.Text);
                            }
                        }

                        if (Configuration.UseFPT)
                        {
                            if (textPayload.Text.Contains("@tp set"))
                            {
                                processFPT(textPayload.Text);
                            }
                        }

                        if (Configuration.UseCommand)
                        {
                            if (textPayload.Text.StartsWith("@CMD"))
                            {
                                processEchoCommand(textPayload.Text);
                            }
                        }
                    }
                }
            }
        }

        #endregion

        public void Dispose()
        {
            // NekoVerifierMain.Dispose();
            Svc.Framework.Update -= underGroundMove;
            Svc.Framework.Update -= quickFace;
            Svc.Framework.Update -= onUpdate;
            WindowSystem.RemoveAllWindows();
            Svc.Chat.ChatMessage -= OnChatMessage;
            Svc.Chat.ChatMessage -= OnTriChatMessage;
            Svc.ClientState.Login -= CheckNekoVerifier;
            Svc.ClientState.Login -= OnCloudAuthLogin;
            // 先停掉房间轮询，再释放 HTTP 客户端；否则轮询可能抓到已释放的 HttpClient。
            Rooms.Dispose();
            RoomWindow.Dispose();
            CloudAuthGate.Dispose();
            ConfigWindow.Dispose();
            MainWindow.Dispose();
            QuickTPWindow.Dispose();
            SpeedTesk.Dispose();
            ECommonsMain.Dispose();
            foreach (var command in CommandsDictionary)
            {
                Svc.Commands.RemoveHandler(command.Key);
            }
        }

        private void onUpdate(object _)
        {
            updateStatus();
            TickCloudAuth();
        }

        private void updateStatus()
        {
            if (StaticUtils.LocalPlayer == null)
                return;

            var currentMap = Svc.ClientState.TerritoryType;
            MapIndex = Configuration.TPLists.FindIndex(x => x.MapId == currentMap);

            if (Configuration.UseQuickTp &&
                MapIndex >= 0 &&
                Configuration.TPLists[MapIndex].UseQuickWindow)
                QuickTPWindow.IsOpen = true;
        }

        private static long _lastTime = DateTimeOffset.Now.ToUnixTimeMilliseconds();

        private static void underGroundMove(IFramework framework)
        {
            if (!Configuration.UseUndergroundMove || StaticUtils.LocalPlayer == null)
                return;
            var now = DateTimeOffset.Now.ToUnixTimeMilliseconds();
            var interval = 10;
            if (now - _lastTime <= interval)
                return;
            var Pi = Math.PI;
            var realSpeed = Configuration.UnderMoveSpeedRatio * 0.06;
            var r = StaticUtils.LocalPlayer.Rotation;
            if (((!Configuration.UseCtrlWToMove) || Svc.KeyState.GetRawValue(VirtualKey.CONTROL) == 1) &&
                Svc.KeyState.GetRawValue(VirtualKey.W) == 1)
            {
                StaticUtils.TeleportMe((float)(StaticUtils.LocalPlayer.Position.X - (realSpeed * Math.Sin(r + Pi))),
                                       StaticUtils.LocalPlayer.Position.Y,
                                       (float)(StaticUtils.LocalPlayer.Position.Z -
                                               (realSpeed * Math.Cos(r + Pi))));
                _lastTime = now;
            }

            if (((Configuration.UseQuickFly) && Svc.KeyState.GetRawValue(VirtualKey.CONTROL) == 1) &&
                Svc.KeyState.GetRawValue(VirtualKey.F) == 1)
            {
                StaticUtils.TeleportMe(StaticUtils.LocalPlayer.Position.X,
                                       (float)(StaticUtils.LocalPlayer.Position.Y + 0.5 * realSpeed),
                                       StaticUtils.LocalPlayer.Position.Z);
                _lastTime = now;
            }

            if (((Configuration.UseQuickDive) && Svc.KeyState.GetRawValue(VirtualKey.CONTROL) == 1) &&
                Svc.KeyState.GetRawValue(VirtualKey.G) == 1)
            {
                StaticUtils.TeleportMe(StaticUtils.LocalPlayer.Position.X,
                                       (float)(StaticUtils.LocalPlayer.Position.Y - 0.5 * realSpeed),
                                       StaticUtils.LocalPlayer.Position.Z);
                _lastTime = now;
            }
        }

        private static void quickFace(IFramework framework)
        {
            if (!Configuration.UseQuickFace)
                return;
            if (Svc.KeyState.GetRawValue(VirtualKey.UP) == 1)
            {
                StaticUtils.Rotation = (float)Math.PI;
                return;
            }

            if (Svc.KeyState.GetRawValue(VirtualKey.LEFT) == 1)
            {
                StaticUtils.Rotation = (float)Math.PI / -2;
                return;
            }

            if (Svc.KeyState.GetRawValue(VirtualKey.DOWN) == 1)
            {
                StaticUtils.Rotation = 0;
                return;
            }

            if (Svc.KeyState.GetRawValue(VirtualKey.RIGHT) == 1)
            {
                StaticUtils.Rotation = (float)Math.PI / 2;
                return;
            }
        }

        private void OnCommand(string command, string args)
        {
#if DEBUG
            PluginLog.Log($"cmd：{command},args：>{args}<");
#endif
            // UI功能

            #region UICMDS

            // 打开主页面
            if (OpenMainWindow.Equals(command))
            {
                MainWindow.IsOpen = true;
                return;
            }

            // 打开设置页面
            if (OpenConfigWindow.Equals(command))
            {
                ConfigWindow.IsOpen = true;
                return;
            }

            if (OpenQuickTeleportPanel.Equals(command))
            {
                if (string.IsNullOrWhiteSpace(args))
                    QuickTPWindow.TogglePanel();
                else
                    QuickTPWindow.OpenPage(args);

                return;
            }

            if (TPAbort.Equals(command))
            {
                QuickTPWindow.CancelPendingOperation();
                return;
            }

            // 云授权：/tpauth 查看状态，/tpauth refresh 立即上报一次
            if (CloudAuthCommand.Equals(command))
            {
                var action = (args ?? "").Trim().ToLowerInvariant();
                if (action is "" or "status" or "状态" or "查询")
                {
                    PrintCloudAuthStatus();
                    return;
                }

                if (action is "refresh" or "刷新" or "reload" or "register")
                {
                    _ = RefreshCloudAuthAsync("手动刷新", notifyInChat: true);
                    return;
                }

                Svc.Chat.PrintError("[XTeleport] 用法：/tpauth 查看状态；/tpauth refresh 立即刷新授权");
                return;
            }

            // 遥控房间：/tproom 打开窗口，其余子命令见 HandleRoomCommand
            if (RoomCommand.Equals(command))
            {
                HandleRoomCommand(args);
                return;
            }

            #endregion

            // 传送功能

            #region TPCMDS

            // 如果当前没有角色，不让你传送
            if (StaticUtils.LocalPlayer == null)
            {
                PluginLog.Error("当前没有角色，无法传送");
                return;
            }

            if (TP2Flag.Equals(command))
            {
                QuickTPWindow.TeleportToFlagCommand();
                return;
            }

            if (TPOffset.Equals(command))
            {
                QuickTPWindow.TeleportByOffsetCommand(args);
                return;
            }

            if (TP2SavedPoint.Equals(command))
            {
                QuickTPWindow.TeleportToSavedPointCommand(args);
                return;
            }

            if (TP2MapMarker.Equals(command))
            {
                QuickTPWindow.TeleportToMarkerCommand(args, quests: false);
                return;
            }

            if (TP2QuestMarker.Equals(command))
            {
                QuickTPWindow.TeleportToMarkerCommand(args, quests: true);
                return;
            }

            if (TP2Ground.Equals(command))
            {
                QuickTPWindow.TeleportToGroundCommand();
                return;
            }

            if (TPBack.Equals(command))
            {
                QuickTPWindow.TeleportBackCommand();
                return;
            }

            if (TPDive.Equals(command))
            {
                var coordinates = args.Split(
                    ' ',
                    StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (coordinates.Length != 3 ||
                    !float.TryParse(coordinates[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var x) ||
                    !float.TryParse(coordinates[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var y) ||
                    !float.TryParse(coordinates[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var z) ||
                    !float.IsFinite(x) ||
                    !float.IsFinite(y) ||
                    !float.IsFinite(z))
                {
                    Svc.Chat.PrintError("格式：/tpdive <x> <y> <z>。");
                    return;
                }

                StaticUtils.TeleportMeByDivePacket(x, y, z);
                return;
            }

            // 安全传送
            if (TPMeSafe.Equals(command))
            {
                var match = posRegexWithID.Match(args);
                if (match.Success)
                {
                    var x = float.Parse(match.Groups["x"].Value);
                    var y = float.Parse(match.Groups["y"].Value);
                    var z = float.Parse(match.Groups["z"].Value);
                    var id = uint.Parse(match.Groups["id"].Value);
                    if (!StaticUtils.IsSameMapId(id))
                        return;
#if DEBUG
                    PluginLog.Log($"将传送到：x = {x}, y = {y}, z = {z}, id = {id}");
#endif
                    StaticUtils.TeleportMe(x, y, z);
                    return;
                }
            }

            // 安全传送（FPT格式）
            if (TPMeSafeXZY.Equals(command))
            {
                var match = posRegexWithID.Match(args);
                if (match.Success)
                {
                    var x = float.Parse(match.Groups["x"].Value);
                    var y = float.Parse(match.Groups["z"].Value);
                    var z = float.Parse(match.Groups["y"].Value);
                    var id = uint.Parse(match.Groups["id"].Value);
                    if (!StaticUtils.IsSameMapId(id))
                        return;
                    StaticUtils.TeleportMe(x, y, z);
                }
            }

            // 强制传送
            if (TPMeUnsafe.Equals(command))
            {
                var match = posRegex.Match(args);
                if (match.Success)
                {
                    var x = float.Parse(match.Groups["x"].Value);
                    var y = float.Parse(match.Groups["y"].Value);
                    var z = float.Parse(match.Groups["z"].Value);
#if DEBUG
                    PluginLog.Log($"将传送到：x = {x}, y = {y}, z = {z}");
#endif
                    StaticUtils.TeleportMe(x, y, z);
                    return;
                }
            }

            // 传送目标到指定坐标
            if (TPTarget.Equals(command))
            {
                var match = posRegex.Match(args);
                if (match.Success)
                {
                    var x = float.Parse(match.Groups["x"].Value);
                    var y = float.Parse(match.Groups["y"].Value);
                    var z = float.Parse(match.Groups["z"].Value);
#if DEBUG
                    PluginLog.Log($"将传送到：x = {x}, y = {y}, z = {z}");
#endif
                    StaticUtils.TeleportTarget(x, y, z);
                    return;
                }
            }

            // 传送目标到自身坐标
            if (TPTargetToMe.Equals(command))
            {
                StaticUtils.TeleportTargetToMe();
                return;
            }

            // 传送自身到目标坐标
            if (TPMeToTarget.Equals(command))
            {
                QuickTPWindow.TeleportToTargetCommand();
                return;
            }

            // 传送到二维坐标
            if (TP2XY.Equals(command))
            {
                var match = pos2Regex.Match(args);
                if (match.Success)
                {
                    var x = float.Parse(match.Groups["x"].Value);
                    var z = float.Parse(match.Groups["z"].Value);
                    StaticUtils.TeleportMe(x, StaticUtils.LocalPlayer.Position.Y, z);
                    return;
                }
            }

            // 传送到小队成员身边
            if (TP2PartyMember.Equals(command))
            {
                var member = int.Parse(args.Trim());
                if (member <= 1 || member > 8)
                {
                    Svc.Chat.PrintError("请输入正确的小队成员编号");
                    return;
                }

                StaticUtils.TeleportToPartyMember(member);
                return;
            }

            // 传送到鼠标位置
            if (TP2Mouse.Equals(command))
            {
                QuickTPWindow.TeleportToMouseCommand();
                return;
            }

            // 保存当前位置
            if (SavePosition.Equals(command))
            {
                DoFastSave();
                return;
            }

            // 加载保存的位置
            if (LoadPosition.Equals(command))
            {
                DoFastLoad();
                return;
            }

            // 传送到标点
            if (TP2Mark.Equals(command))
            {
                QuickTPWindow.TeleportToWaymarkCommand(args);
                return;
            }

            if (SavePositionToList.Equals(command))
            {
                // 获取当前地图的传送列表
                var lists = Configuration.TPLists.Where(list => list.MapId == Svc.ClientState.TerritoryType);
                if (lists.Any())
                {
                    lists.ToList()[0].TPs.Add(new TP("无", StaticUtils.LocalPlayer.Position));
                    Configuration.Save();
                }
                else
                {
                    var newMap = new TPList(Svc.ClientState.TerritoryType);
                    newMap.TPs.Add(new TP("无", StaticUtils.LocalPlayer.Position));
                    Configuration.TPLists.Add(newMap);
                    Configuration.Save();
                }

                return;
            }

            if (SaveMouseToList.Equals(command))
            {
                var mo = StaticUtils.MousePos();
                if (mo.X == 0 && mo.Y == 0 && mo.Z == 0)
                {
                    Svc.Chat.PrintError("请先移动鼠标到有效位置");
                    return;
                }

                // 获取当前地图的传送列表
                var lists = Configuration.TPLists.Where(list => list.MapId == Svc.ClientState.TerritoryType);
                if (lists.Any())
                {
                    lists.ToList()[0].TPs.Add(new TP("无", mo));
                    Configuration.Save();
                }
                else
                {
                    var newMap = new TPList(Svc.ClientState.TerritoryType);
                    newMap.TPs.Add(new TP("无", mo));
                    Configuration.TPLists.Add(newMap);
                    Configuration.Save();
                }

                return;
            }

            // 在y轴传送
            if (MoveY.Equals(command))
            {
                if (args == null)
                {
                    Svc.Chat.PrintError("请输入y轴偏移量");
                    return;
                }

                var y = float.Parse(args.Trim());
                var pos = StaticUtils.LocalPlayer.Position;
                StaticUtils.TeleportMe(pos.X, pos.Y + y, pos.Z);
                return;
            }

            // 依照面向传送
            if (TPFace.Equals(command))
            {
                var input = args.Trim();        // 去除字符串前后的空白字符
                var numbers = input.Split(' '); // 使用空格将字符串拆分成数组

                if (numbers.Length != 2)
                {
                    Svc.Chat.PrintError("输入必须包含两个由空格分隔的数字。");
                }

                if (float.TryParse(numbers[0], out var angle) && float.TryParse(numbers[1], out var distance))
                {
                    PluginLog.Log($"第一个数字是 {angle}, 第二个数字是 {distance}");
                    // 玩家当前位置
                    var x = StaticUtils.LocalPlayer.Position.X;
                    var z = StaticUtils.LocalPlayer.Position.Z;
                    var angleRadians =
                        (float)(StaticUtils.Rotation -
                                StaticUtils.ConvertDegreesToRadians(angle)); // 将角度转换为弧度，并做适当的转换以匹配我们的坐标系统
                    var xNew = x + (distance * (float)Math.Sin(angleRadians));
                    var zNew = z + (distance * (float)Math.Cos(angleRadians));
                    StaticUtils.TeleportMe(xNew, StaticUtils.LocalPlayer.Position.Y, zNew);
                }
                else
                {
                    Svc.Chat.PrintError("无法解析输入为浮点数。");
                }
            }

            #endregion

            // 面向功能
            if (SetRot.Equals(command))
            {
                if (args == null)
                {
                    Svc.Chat.PrintError("请输入角度");
                    return;
                }
                else
                {
                    var rot = float.Parse(args.Trim());
                    StaticUtils.Rotation = NormalizeAngle(rot);
                    return;
                }
            }
        }

        // 角度辅助函数
        internal static float NormalizeAngle(float angle)
        {
            angle %= 360;
            if (angle > 180)
                return (angle - 360) / 180 * (float)Math.PI;
            else if (angle < -180)
                return (angle + 360) / 180 * (float)Math.PI;
            return angle / 180 * (float)Math.PI;
        }

        // 判断旧版激活码（码1）是否对应机器码。
        //
        // 旧码现在默认停用：功能一律由云授权的 features 决定。
        // 原来这里还有一个硬编码万能码（LocalActivation == "闲鱼小店死个妈"），
        // 那等于一个能白嫖全部功能的后门，已经删掉。
        // 保留代码路径 + 开关，只是为了万一旧渠道还要继续发码时能一键恢复。
        internal static void CheckActivation()
        {
            if (Configuration is null || !Configuration.LegacyLocalActivationEnabled)
            {
                enable = false;
                return;
            }

            var activationCode = MachineCodeGenerator.GenerateActivationCode(MacId, 1);
            enable = !string.IsNullOrEmpty(Configuration.LocalActivation) &&
                     activationCode.Equals(Configuration.LocalActivation);
        }

        internal static void CheckActivationPro()
        {
            if (Configuration is null || !Configuration.LegacyLocalActivationEnabled)
            {
                enablePro = false;
                return;
            }

            var activationCode = MachineCodeGenerator.GenerateActivationCode(MacIdV2, 2);
            enablePro = !string.IsNullOrEmpty(Configuration.LocalActivationPro) &&
                        activationCode.Equals(Configuration.LocalActivationPro);
        }

        internal static void CheckNekoVerifier()
        {
            CheckActivation();
            CheckActivationPro();
            nekoVerify = true;
        }

        #region 功能门禁（云授权为主，旧激活码默认停用）

        // 云授权是唯一权威：status=ok 且 features 里带这个功能才开放。
        // 旧版手动发码只在设置里显式打开「旧版激活码」开关后才参与判定，
        // 默认是关的——避免出现第二套绕过云端的入口。
        // 两条路都在「执行前」判断，不能只在界面上藏按钮（指南第 3.2 节）。

        private static bool LegacyActivationEnabled =>
            Configuration is not null && Configuration.LegacyLocalActivationEnabled;

        /// <summary>普通传送：云端 NormalTeleport（或显式开启的旧码1）。</summary>
        internal static bool AllowsNormalTp =>
            CloudAuthGate.IsFeatureEnabled(CloudAuthFeatures.NormalTeleport) ||
            (LegacyActivationEnabled && enable && nekoVerify);

        /// <summary>潜水发包 TP：云端 DivePacketTeleport（或显式开启的旧码2）。</summary>
        internal static bool AllowsDiveTp =>
            CloudAuthGate.IsFeatureEnabled(CloudAuthFeatures.DivePacketTeleport) ||
            (LegacyActivationEnabled && enablePro && nekoVerify);

        /// <summary>组队传送：云端 PartyTeleport（或显式开启的旧码2）。</summary>
        internal static bool AllowsPartyTp =>
            CloudAuthGate.IsFeatureEnabled(CloudAuthFeatures.PartyTeleport) ||
            (LegacyActivationEnabled && enablePro && nekoVerify);

        // 获取当前激活状态
        internal static bool GetActivation() => AllowsNormalTp;

        internal static bool GetActivationLocal() =>
            CloudAuthGate.IsAuthenticated || (LegacyActivationEnabled && enable);

        internal static bool GetActivationPro() => AllowsDiveTp || AllowsPartyTp;

        internal static bool GetLegacyActivationActive() =>
            LegacyActivationEnabled && (enable || enablePro);

        #endregion

        internal void DrawUI()
        {
            // 建房/加入完成后要把邀请文本塞进剪贴板，而剪贴板只能在 ImGui 帧里碰，
            // 所以放在这里每帧检查一次（窗口关着也要生效）。
            RoomWindow.Tick();
            QuickTPFloatingWindow.IsOpen = true;
            WindowSystem.Draw();
            PartyListTeleportOverlay.Draw();
        }

        internal void DrawList() => QuickTPWindow.OpenSavedPointsPage(showAll: true);

        internal void DrawMain() => MainWindow.Toggle();

        internal void DrawQuickTP() => QuickTPWindow.TogglePanel();

        internal void DrawConfigUI() => ConfigWindow.IsOpen = true;

        internal void DrawXCountUI() => XCountWindow.IsOpen = true;

        internal void DrawRoomUI() => RoomWindow.IsOpen = true;

        /// <summary>
        /// /tproom 的子命令分发。无参数时打开窗口。
        /// 遥控功能默认不给任何人开，所以每个入口都先过 FeatureEnabled（在 RoomController 里）。
        /// </summary>
        private void HandleRoomCommand(string? args)
        {
            var parts = (args ?? string.Empty).Trim()
                .Split(' ', StringSplitOptions.RemoveEmptyEntries);

            if (parts.Length == 0)
            {
                RoomWindow.IsOpen = true;
                return;
            }

            var sub = parts[0].ToLowerInvariant();
            switch (sub)
            {
                case "create" or "创建" or "开房":
                    if (parts.Length < 2)
                    {
                        Svc.Chat.PrintError("[XTeleport][遥控] 用法：/tproom create 密码 [房间名]");
                        return;
                    }

                    var roomName = parts.Length > 2 ? string.Join(' ', parts.Skip(2)) : null;
                    _ = ReportRoomActionAsync(Rooms.CreateRoomAsync(parts[1], roomName));
                    return;

                case "join" or "加入":
                    if (parts.Length < 3)
                    {
                        Svc.Chat.PrintError("[XTeleport][遥控] 用法：/tproom join 房号 密码");
                        return;
                    }

                    _ = ReportRoomActionAsync(Rooms.JoinRoomAsync(parts[1], parts[2]));
                    return;

                case "gather" or "集合":
                    _ = ReportRoomActionAsync(Rooms.SendGatherAsync());
                    return;

                case "follow" or "跟随":
                    var enable = parts.Length < 2 || parts[1].ToLowerInvariant() is "on" or "1" or "开" or "true";
                    Rooms.SetFollow(enable);
                    return;

                case "stop" or "停止":
                    _ = ReportRoomActionAsync(Rooms.SendStopAsync());
                    return;

                case "leave" or "离开":
                    _ = ReportRoomActionAsync(Rooms.LeaveRoomAsync());
                    return;

                case "close" or "关闭":
                    _ = ReportRoomActionAsync(Rooms.CloseRoomAsync());
                    return;

                case "status" or "状态":
                    PrintRoomStatus();
                    return;

                case "invite" or "邀请" or "复制":
                    if (!Rooms.InRoom)
                    {
                        Svc.Chat.PrintError("[XTeleport][遥控] 还没进房间，没有可邀请的内容。");
                        return;
                    }

                    Rooms.RequestInviteCopy();
                    Svc.Chat.Print($"[XTeleport][遥控] 邀请文本已放入剪贴板：{Rooms.JoinCommandText}");
                    return;

                default:
                    RoomWindow.IsOpen = true;
                    return;
            }
        }

        private void PrintRoomStatus()
        {
            if (!Rooms.FeatureEnabled)
            {
                Svc.Chat.PrintError("[XTeleport][遥控] 遥控功能未开通，请联系管理员发放。");
                return;
            }

            if (!Rooms.InRoom)
            {
                Svc.Chat.Print("[XTeleport][遥控] 当前不在房间里。用 /tproom 打开窗口创建或加入。");
                return;
            }

            Svc.Chat.Print($"[XTeleport][遥控] 房间 {Rooms.RoomCode}（{(Rooms.IsOwner ? "房主" : "成员")}）｜" +
                           $"在线 {Rooms.OnlineCount}/{Rooms.Members.Length} 人｜跟随：{(Rooms.Following ? "开" : "关")}｜" +
                           $"同步：{(Rooms.LastSyncAt is { } at ? at.ToString("HH:mm:ss") : "未同步")}");
        }

        private static async Task ReportRoomActionAsync(Task<string?> action)
        {
            try
            {
                var error = await action.ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(error))
                    Svc.Chat.PrintError($"[XTeleport][遥控] {error}");
            }
            catch (Exception ex)
            {
                Svc.Chat.PrintError($"[XTeleport][遥控] 操作失败：{ex.Message}");
            }
        }

        // 快速传送
        internal void DoFastLoad()
        {
            if (StaticUtils.IsSameMapId(Configuration.EasyTPMap))
            {
                StaticUtils.TeleportMe(Configuration.EasyTP);
            }
        }

        // 快速保存位置
        internal void DoFastSave()
        {
            Configuration.EasyTP = StaticUtils.LocalPlayer.Position;
            Configuration.EasyTPMap = Svc.ClientState.TerritoryType;
            Configuration.Save();
        }

        // 刷新技速咏速
        private void RefreshSpeed(object sender, ElapsedEventArgs e)
        {
            // 这里是每隔一定间隔要执行的代码
            if (StaticUtils.LocalPlayer == null)
                return;


            if (Configuration.UseSkillSpeed)
            {
                if (StaticUtils.CurrentSkillSpeed != Configuration.SkillSpeed)
                {
                    StaticUtils.CurrentSkillSpeed = Configuration.SkillSpeed;
                }
            }

            if (Configuration.UseSpellSpeed)
            {
                if (StaticUtils.CurrentSpellSpeed != Configuration.SpellSpeed)
                {
                    StaticUtils.CurrentSpellSpeed = Configuration.SpellSpeed;
                }
            }
        }
    }
}
