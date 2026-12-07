#nullable enable

using ECommons.DalamudServices;
using ECommons.Logging;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Teleport.CloudAuth;

namespace Teleport;

/// <summary>
/// 遥控房间（多人联动传送）的插件侧控制器。
///
/// 分工是刻意的：车头发指令 → 服务端只做转发 → 每个成员自己决定要不要动。
/// 所有传送门禁都还是走 StaticUtils 那套本地判定
/// （云端功能位、普通/潜水传送授权、绿玩人数阈值、1165/1197 区域拦截），
/// 遥控功能不绕过任何一条，也不会因为房主发指令就替别人跳过安全检查。
/// </summary>
internal sealed class RoomController : IDisposable
{
    // 车头要尽快把位置推上去（跟随靠它），所以短轮询 + 3 秒间隔；
    // 成员用长轮询，10 秒才一次请求，一个 8 人房间也就每秒零点几个请求。
    private const int OwnerPollWaitSeconds = 0;
    private const int MemberPollWaitSeconds = 10;
    private const int OwnerPollIntervalMs = 3000;
    private const int MemberPollIntervalMs = 1200;

    private const double FollowDistanceMeters = 5.0;
    private const long TeleportCooldownMs = 2000;
    private const int MaxScriptSteps = 64;
    private const int MaxScriptSeconds = 120;

    /// <summary>
    /// 命令名只在这里定义一次：窗口里的复制按钮、聊天提示、宏提示都从这里拼，
    /// 免得再出现「复制出去的命令拼错、玩家粘贴报未知命令」这种事。
    /// </summary>
    internal const string CommandName = "/tproom";

    private readonly RoomClient client;
    private readonly object sync = new();

    private CancellationTokenSource? loopCts;
    private CancellationTokenSource? scriptCts;

    private string? ownerToken;
    private string? memberToken;
    private string? selfCharacterName;
    private Guid? selfMemberId;
    private long lastSeq;
    private long lastExecutedSeq;
    private long nextTeleportAtMs;
    private int followEnabled;

    /// <summary>本次会话的房间密码，只用于拼「加入指令」复制给队友，不写进配置。</summary>
    private string? joinPassword;

    /// <summary>
    /// 一到就自动复制邀请文本的标记。ImGui 的剪贴板只能在 UI 线程碰，
    /// 所以异步的建房 / 加入完成后只置个标记，由窗口在画帧时消费。
    /// </summary>
    private int autoCopyPending;

    public RoomController()
    {
        client = CloudAuthGate.CreateRoomClient();
    }

    #region 状态（UI 读取）

    public bool InRoom => !string.IsNullOrEmpty(memberToken);

    public bool IsOwner { get; private set; }

    public string? RoomCode { get; private set; }

    public string? RoomName { get; private set; }

    public string StatusText { get; private set; } = "未加入房间";

    public RoomMemberDto[] Members { get; private set; } = Array.Empty<RoomMemberDto>();

    public RoomLeaderPosition? Leader { get; private set; }

    public DateTimeOffset? ExpiresAt { get; private set; }

    public DateTimeOffset? LastSyncAt { get; private set; }

    public bool Following => Volatile.Read(ref followEnabled) != 0;

    public bool ScriptRunning { get; private set; }

    public string ScriptStatus { get; private set; } = "";

    public string? SelfCharacterName => selfCharacterName;

    public Guid? SelfMemberId => selfMemberId;

    /// <summary>本次会话的房间密码（内存，不落配置）。</summary>
    public string? JoinPassword => joinPassword;

    /// <summary>
    /// 复制给队友的一行加入指令。密码已知就带上，未知时留占位让房主自己补。
    /// </summary>
    public string? JoinCommandText => string.IsNullOrEmpty(RoomCode)
        ? null
        : string.IsNullOrEmpty(joinPassword)
            ? $"{CommandName} join {RoomCode} <密码>"
            : $"{CommandName} join {RoomCode} {joinPassword}";

    /// <summary>
    /// 整段邀请文本：直接粘到 QQ / 游戏聊天里，队友照抄第二行就能进房。
    /// </summary>
    public string InviteText
    {
        get
        {
            if (string.IsNullOrEmpty(RoomCode))
                return string.Empty;

            var password = string.IsNullOrEmpty(joinPassword) ? "<密码>" : joinPassword;
            var roomName = string.IsNullOrWhiteSpace(RoomName) ? string.Empty : $"（{RoomName}）";
            var command = JoinCommandText ?? $"{CommandName} join {RoomCode} {password}";

            return string.Join('\n',
                $"【XTeleport 遥控房间】{RoomCode}{roomName}  密码：{password}",
                $"进游戏后粘贴这一行：{command}",
                $"想跟着车头走就在遥控窗口勾「跟随车头」；车头打 {CommandName} gather 会把全员拉到他身边。");
        }
    }

    /// <summary>UI 线程调用：是否有一次待自动复制的邀请文本。</summary>
    public bool ConsumeAutoCopy() => Interlocked.Exchange(ref autoCopyPending, 0) == 1;

    /// <summary>让窗口在下一帧把邀请文本放进剪贴板（供 /tproom invite 用）。</summary>
    public void RequestInviteCopy()
    {
        if (InRoom)
            Interlocked.Exchange(ref autoCopyPending, 1);
    }

    /// <summary>遥控功能位：默认不给任何人发，管理员在后台按许可证勾选。</summary>
    public bool FeatureEnabled => CloudAuthGate.IsFeatureEnabled(CloudAuthFeatures.RemoteControl);

    public int OnlineCount => Members.Count(m => m.Online);

    #endregion

    #region 建房 / 加入 / 离开

    /// <summary>创建房间。返回 null 表示成功，否则是给玩家看的失败原因。</summary>
    public async Task<string?> CreateRoomAsync(string password, string? name)
    {
        if (!FeatureEnabled)
            return "遥控功能未开通，请联系管理员发放。";

        if (!TryBuildAccount(out var characterName, out var worldId, out var territoryId, out var failure))
            return failure;

        if (password.Length < 4)
            return "房间密码至少 4 位。";

        var result = await client.CreateAsync(
            Plugin.Configuration.InstallationId,
            characterName,
            worldId,
            territoryId,
            password,
            name,
            null).ConfigureAwait(false);

        if (!result.IsOk)
            return DescribeFailure(result.Status, result.Message) ?? "创建房间失败。";

        joinPassword = password;

        ApplyRoom(
            ownerToken: result.OwnerToken,
            memberToken: result.MemberToken,
            code: result.RoomCode,
            name: result.Name,
            isOwner: true,
            seq: result.LatestSeq,
            memberId: result.MemberId,
            characterName: characterName,
            expiresAt: result.ExpiresAt);

        StartLoop();
        Interlocked.Exchange(ref autoCopyPending, 1);
        Svc.Chat.Print($"[XTeleport][遥控] 房间已创建：{result.RoomCode}（{result.MemberLimit} 人上限）");
        // 邀请文本已经进剪贴板，直接在聊天栏把可复制的加入指令也打一遍（聊天框里能选中复制）。
        Svc.Chat.Print($"[XTeleport][遥控] 邀请文本已复制到剪贴板；加入指令：{JoinCommandText}");
        return null;
    }

    /// <summary>加入房间。返回 null 表示成功。</summary>
    public async Task<string?> JoinRoomAsync(string roomCode, string password)
    {
        if (!FeatureEnabled)
            return "遥控功能未开通，请联系管理员发放。";

        if (string.IsNullOrWhiteSpace(roomCode))
            return "请填写房号。";

        if (!TryBuildAccount(out var characterName, out var worldId, out var territoryId, out var failure))
            return failure;

        var result = await client.JoinAsync(
            Plugin.Configuration.InstallationId,
            roomCode.Trim(),
            password,
            characterName,
            worldId,
            territoryId).ConfigureAwait(false);

        if (!result.IsOk)
            return DescribeFailure(result.Status, result.Message) ?? "加入房间失败。";

        joinPassword = password;

        ApplyRoom(
            ownerToken: null,
            memberToken: result.MemberToken,
            code: result.RoomCode,
            name: result.Name,
            isOwner: false,
            seq: result.LatestSeq,
            memberId: result.MemberId,
            characterName: characterName,
            expiresAt: result.ExpiresAt);

        Members = result.Members;
        Leader = result.Leader;

        // 记住上次的房号，下次开窗口默认填上。
        Plugin.Configuration.RoomLastCode = result.RoomCode ?? roomCode.Trim();
        Plugin.Configuration.Save();

        StartLoop();
        Interlocked.Exchange(ref autoCopyPending, 1);
        Svc.Chat.Print($"[XTeleport][遥控] 已加入房间 {result.RoomCode}（{result.Members.Length} 人），" +
                       "要跟着车头走请在窗口里勾选「跟随车头」。");
        return null;
    }

    public async Task<string?> LeaveRoomAsync()
    {
        var token = memberToken;
        StopLoop();
        StopScript();
        ResetRoomState();

        if (string.IsNullOrEmpty(token))
            return null;

        var result = await client.LeaveAsync(token).ConfigureAwait(false);
        return result.IsOk ? null : DescribeFailure(result.Status, result.Message);
    }

    public async Task<string?> CloseRoomAsync()
    {
        var token = ownerToken;
        StopLoop();
        StopScript();
        ResetRoomState();

        if (string.IsNullOrEmpty(token))
            return "只有房主可以关闭房间。";

        var result = await client.CloseAsync(token).ConfigureAwait(false);
        return result.IsOk ? null : DescribeFailure(result.Status, result.Message);
    }

    public async Task<string?> KickAsync(Guid memberId)
    {
        if (!IsOwner || string.IsNullOrEmpty(ownerToken))
            return "只有房主可以移出成员。";

        var result = await client.KickAsync(ownerToken, memberId).ConfigureAwait(false);
        return result.IsOk ? null : DescribeFailure(result.Status, result.Message);
    }

    #endregion

    #region 指令

    /// <summary>集合：把所有成员拽到车头身边。返回 null 表示已下发。</summary>
    public async Task<string?> SendGatherAsync()
    {
        if (!IsOwner || string.IsNullOrEmpty(ownerToken))
            return "只有房主可以发集合指令。";

        var player = StaticUtils.LocalPlayer;
        if (player is null)
            return "还没进游戏，读不到自己的坐标。";

        var payload = new
        {
            territoryId = (int)Svc.ClientState.TerritoryType,
            x = player.Position.X,
            y = player.Position.Y,
            z = player.Position.Z
        };

        var result = await client.SendCommandAsync(
            ownerToken,
            RoomCommandKinds.Gather,
            JsonSerializer.Serialize(payload)).ConfigureAwait(false);

        if (!result.IsOk)
            return DescribeFailure(result.Status, result.Message) ?? "指令发送失败。";

        Svc.Chat.Print($"[XTeleport][遥控] 已发送集合指令（#{result.Seq}）。");
        return null;
    }

    public async Task<string?> SendStopAsync()
    {
        if (!IsOwner || string.IsNullOrEmpty(ownerToken))
            return "只有房主可以发停止指令。";

        var result = await client.SendCommandAsync(ownerToken, RoomCommandKinds.Stop, "{}").ConfigureAwait(false);
        return result.IsOk ? null : DescribeFailure(result.Status, result.Message);
    }

    public async Task<string?> SendScriptAsync(string scriptJson)
    {
        if (!IsOwner || string.IsNullOrEmpty(ownerToken))
            return "只有房主可以发脚本。";

        if (string.IsNullOrWhiteSpace(scriptJson))
            return "脚本内容为空。";

        if (scriptJson.Length > 8000)
            return "脚本太长了（上限 8KB）。";

        var result = await client.SendCommandAsync(ownerToken, RoomCommandKinds.Script, scriptJson)
            .ConfigureAwait(false);

        return result.IsOk ? null : DescribeFailure(result.Status, result.Message);
    }

    public async Task<string?> SendAnnounceAsync(string text)
    {
        if (!IsOwner || string.IsNullOrEmpty(ownerToken))
            return "只有房主可以发提示。";

        var payload = JsonSerializer.Serialize(new { text });
        var result = await client.SendCommandAsync(ownerToken, RoomCommandKinds.Announce, payload)
            .ConfigureAwait(false);

        return result.IsOk ? null : DescribeFailure(result.Status, result.Message);
    }

    /// <summary>成员自己勾「跟随车头」。这个开关只影响自己，服务端只负责让房主看得见。</summary>
    public void SetFollow(bool enabled)
    {
        Volatile.Write(ref followEnabled, enabled ? 1 : 0);
        Plugin.Configuration.RoomFollowPreferred = enabled;
        Plugin.Configuration.Save();

        Svc.Chat.Print(enabled
            ? "[XTeleport][遥控] 已开启跟随车头，距离超过 5 米会自动跟过去。"
            : "[XTeleport][遥控] 已关闭跟随。");
    }

    public void ToggleFollow() => SetFollow(!Following);

    #endregion

    #region 轮询

    private void StartLoop()
    {
        CancellationToken token;
        lock (sync)
        {
            loopCts?.Cancel();
            loopCts = new CancellationTokenSource();
            token = loopCts.Token;
        }

        _ = Task.Run(() => PollLoopAsync(token), token);
    }

    private void StopLoop()
    {
        lock (sync)
        {
            try
            {
                loopCts?.Cancel();
            }
            catch
            {
                // 取消本身失败无所谓，循环下一轮会自然退出。
            }

            loopCts = null;
        }
    }

    private async Task PollLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            var token = memberToken;
            if (string.IsNullOrEmpty(token))
                return;

            var wait = IsOwner ? OwnerPollWaitSeconds : MemberPollWaitSeconds;
            var position = IsOwner ? BuildLeaderPosition() : null;

            RoomPollResult result;
            try
            {
                result = await client.PollAsync(token, lastSeq, wait, position, Following, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                PluginLog.Warning($"[XTeleport][遥控] 轮询异常：{ex.Message}");
                await DelaySafe(3000, cancellationToken).ConfigureAwait(false);
                continue;
            }

            if (!result.IsOk)
            {
                if (result.IsTerminal)
                {
                    var reason = DescribeFailure(result.Status, result.Message) ?? result.Status;
                    StatusText = reason;
                    Svc.Chat.PrintError($"[XTeleport][遥控] {reason}");
                    StopScript();
                    ResetRoomState();
                    return;
                }

                StatusText = "房间服务暂时连不上，正在重试…";
                await DelaySafe(2000, cancellationToken).ConfigureAwait(false);
                continue;
            }

            Members = result.Members;
            Leader = result.Leader;
            ExpiresAt = result.ExpiresAt;
            LastSyncAt = DateTimeOffset.Now;
            StatusText = $"房间 {RoomCode}｜在线 {OnlineCount}/{Members.Length} 人";

            if (result.Commands.Length > 0)
            {
                foreach (var command in result.Commands)
                    HandleCommand(command);
            }

            lastSeq = Math.Max(lastSeq, result.Seq);

            // 跟随是每帧判断的轻活，放到框架线程执行，避免和游戏对象的读取撞线程。
            _ = Svc.Framework.RunOnFrameworkThread(ApplyFollow);

            await DelaySafe(IsOwner ? OwnerPollIntervalMs : MemberPollIntervalMs, cancellationToken)
                .ConfigureAwait(false);
        }
    }

    private static async Task DelaySafe(int milliseconds, CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(milliseconds, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // 正常退出路径。
        }
    }

    private RoomLeaderPosition? BuildLeaderPosition()
    {
        var player = StaticUtils.LocalPlayer;
        if (player is null)
            return null;

        var territory = Svc.ClientState.TerritoryType;
        if (territory == 0)
            return null;

        return new RoomLeaderPosition
        {
            TerritoryId = (int)territory,
            X = player.Position.X,
            Y = player.Position.Y,
            Z = player.Position.Z,
            UpdatedAt = DateTimeOffset.UtcNow
        };
    }

    #endregion

    #region 指令执行

    private void HandleCommand(RoomCommandDto command)
    {
        // 服务端已按 seq 增量下发，这里再保一道，防止网络重试导致重复执行。
        if (command.Seq <= lastExecutedSeq)
            return;

        lastExecutedSeq = command.Seq;

        switch (command.Kind)
        {
            case RoomCommandKinds.Gather:
            case RoomCommandKinds.TeleportToCoords:
                _ = Svc.Framework.RunOnFrameworkThread(() => ExecuteTeleportCommand(command));
                break;

            case RoomCommandKinds.TeleportToMember:
                _ = Svc.Framework.RunOnFrameworkThread(() => ExecuteTeleportToMember(command));
                break;

            case RoomCommandKinds.Script:
                StartScript(command);
                break;

            case RoomCommandKinds.Stop:
                SetFollowSilently(false);
                StopScript();
                Svc.Chat.Print("[XTeleport][遥控] 房主已停止跟随 / 脚本。");
                break;

            case RoomCommandKinds.Announce:
                if (TryReadString(command.PayloadJson, "text", out var text) && !string.IsNullOrWhiteSpace(text))
                    Svc.Chat.Print($"[XTeleport][遥控] 房主：{text}");
                break;
        }
    }

    private void ExecuteTeleportCommand(RoomCommandDto command)
    {
        // 自己发的集合指令不用执行（目标就是自己脚下）。
        if (IsOwner && string.Equals(command.IssuedByName, selfCharacterName, StringComparison.Ordinal))
            return;

        if (!TryReadInt(command.PayloadJson, "territoryId", out var territoryId) || territoryId <= 0)
            return;

        if (!TryReadPosition(command.PayloadJson, out var position))
            return;

        ExecuteTeleport(territoryId, position, "集合");
    }

    private void ExecuteTeleportToMember(RoomCommandDto command)
    {
        if (!TryReadString(command.PayloadJson, "characterName", out var name) || string.IsNullOrWhiteSpace(name))
            return;

        ExecuteTeleportToMemberName(name);
    }

    private void ExecuteTeleportToMemberName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return;

        var member = StaticUtils.GetPartyMemberByName(name);
        if (member is null)
        {
            Svc.Chat.Print($"[XTeleport][遥控] 队伍里找不到「{name}」，跳过这一步。");
            return;
        }

        ExecuteTeleport((int)Svc.ClientState.TerritoryType, member.Position, $"传送到 {name}");
    }

    /// <summary>
    /// 统一的传送出口。地图不一致直接跳过（跨图 TP 只会让人物卡在加载里），
    /// 需要潜水包的图走潜水发包，其余走普通传送；两者都受本地授权门禁约束。
    /// </summary>
    private bool ExecuteTeleport(int territoryId, Vector3 target, string reason)
    {
        var player = StaticUtils.LocalPlayer;
        if (player is null)
            return false;

        if (Svc.ClientState.TerritoryType != (uint)territoryId)
        {
            Svc.Chat.Print($"[XTeleport][遥控] 房主在另一个地图（{territoryId}），已跳过这次传送。");
            return false;
        }

        var now = Environment.TickCount64;
        if (now < Interlocked.Read(ref nextTeleportAtMs))
            return false;

        if (!Plugin.AllowsNormalTp)
        {
            Svc.Chat.PrintError("[XTeleport][遥控] 云端授权未开通普通传送，遥控传送已跳过。");
            return false;
        }

        Interlocked.Exchange(ref nextTeleportAtMs, now + TeleportCooldownMs);

        if (Plugin.AllowsDiveTp && DiveTpTerritoryHelper.ShouldUseDivePacket(player.Position, target))
        {
            PluginLog.Log($"[XTeleport][遥控] {reason} → 潜水发包");
            StaticUtils.TeleportMeByDivePacket(target);
        }
        else
        {
            PluginLog.Log($"[XTeleport][遥控] {reason} → 普通传送");
            StaticUtils.TeleportMe(target);
        }

        return true;
    }

    private void ApplyFollow()
    {
        if (!Following || !InRoom)
            return;

        var leader = Leader;
        var player = StaticUtils.LocalPlayer;
        if (leader is null || player is null)
            return;

        if (Svc.ClientState.TerritoryType != (uint)leader.TerritoryId)
            return;

        var target = new Vector3(leader.X, leader.Y, leader.Z);
        var threshold = (float)(FollowDistanceMeters * FollowDistanceMeters);
        if (Vector3.DistanceSquared(player.Position, target) < threshold)
            return;

        ExecuteTeleport(leader.TerritoryId, target, "跟随车头");
    }

    private void SetFollowSilently(bool enabled)
    {
        Volatile.Write(ref followEnabled, enabled ? 1 : 0);
        Plugin.Configuration.RoomFollowPreferred = enabled;
        Plugin.Configuration.Save();
    }

    #endregion

    #region 脚本

    private void StartScript(RoomCommandDto command)
    {
        StopScript();

        var steps = ParseScriptSteps(command.PayloadJson);
        if (steps.Count == 0)
        {
            Svc.Chat.PrintError("[XTeleport][遥控] 收到脚本，但内容为空或格式不对。");
            return;
        }

        if (steps.Count > MaxScriptSteps)
            steps = steps.Take(MaxScriptSteps).ToList();

        var cts = new CancellationTokenSource(TimeSpan.FromSeconds(MaxScriptSeconds));
        scriptCts = cts;
        ScriptRunning = true;
        ScriptStatus = $"脚本执行中（{steps.Count} 步）";

        Svc.Chat.Print($"[XTeleport][遥控] 开始执行房主下发的脚本（{steps.Count} 步）。");

        _ = Task.Run(() => ExecuteScriptAsync(steps, cts.Token));
    }

    private void StopScript()
    {
        lock (sync)
        {
            try
            {
                scriptCts?.Cancel();
            }
            catch
            {
                // 忽略。
            }

            scriptCts = null;
        }

        ScriptRunning = false;
    }

    private async Task ExecuteScriptAsync(List<ScriptStep> steps, CancellationToken cancellationToken)
    {
        try
        {
            foreach (var step in steps)
            {
                cancellationToken.ThrowIfCancellationRequested();

                switch (step.Kind)
                {
                    case "tp":
                        if (step.TerritoryId is { } territoryId && step.Position is { } position)
                        {
                            await RunOnFrameworkThreadAsync(
                                () => ExecuteTeleport(territoryId, position, "脚本"),
                                cancellationToken).ConfigureAwait(false);
                        }

                        break;

                    case "tp_member":
                        await RunOnFrameworkThreadAsync(
                            () => ExecuteTeleportToMemberName(step.TargetName),
                            cancellationToken).ConfigureAwait(false);
                        break;

                    case "chat":
                        if (!string.IsNullOrWhiteSpace(step.Text))
                            Svc.Chat.Print($"[XTeleport][遥控] {step.Text}");
                        break;

                    case "wait":
                        await Task.Delay(Math.Clamp(step.WaitMs, 100, 30_000), cancellationToken)
                            .ConfigureAwait(false);
                        break;

                    case "vnav":
                        Svc.Chat.PrintError("[XTeleport][遥控] 脚本里的寻路步骤已跳过（本插件不接管 vnavmesh）。");
                        break;

                    case "stop":
                        ScriptStatus = "脚本遇到 stop，已结束";
                        return;
                }

                // 每一步之间留一点缝，别把游戏线程和服务器都刷爆。
                await Task.Delay(300, cancellationToken).ConfigureAwait(false);
            }

            ScriptStatus = "脚本执行完成";
        }
        catch (OperationCanceledException)
        {
            ScriptStatus = "脚本已中止";
        }
        catch (Exception ex)
        {
            PluginLog.Warning($"[XTeleport][遥控] 脚本执行异常：{ex}");
            ScriptStatus = "脚本异常，已停止";
        }
        finally
        {
            ScriptRunning = false;
        }
    }

    private static Task RunOnFrameworkThreadAsync(Action action, CancellationToken cancellationToken)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        Svc.Framework.RunOnFrameworkThread(() =>
        {
            try
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    completion.TrySetCanceled(cancellationToken);
                    return;
                }

                action();
                completion.TrySetResult();
            }
            catch (Exception ex)
            {
                completion.TrySetException(ex);
            }
        });

        return completion.Task;
    }

    private static List<ScriptStep> ParseScriptSteps(string payloadJson)
    {
        var steps = new List<ScriptStep>();
        try
        {
            using var document = JsonDocument.Parse(payloadJson);
            var root = document.RootElement;
            JsonElement array;

            if (root.ValueKind == JsonValueKind.Array)
                array = root;
            else if (root.ValueKind == JsonValueKind.Object &&
                     root.TryGetProperty("steps", out var stepsProperty) &&
                     stepsProperty.ValueKind == JsonValueKind.Array)
                array = stepsProperty;
            else
                return steps;

            foreach (var item in array.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                    continue;

                var kind = ReadString(item, "kind")?.Trim().ToLowerInvariant() ?? "";
                if (kind.Length == 0)
                    continue;

                steps.Add(new ScriptStep(
                    kind,
                    ReadInt(item, "territoryId"),
                    TryReadPosition(item, out var position) ? position : null,
                    ReadString(item, "characterName") ?? ReadString(item, "name"),
                    ReadString(item, "text"),
                    ReadInt(item, "ms") ?? ReadInt(item, "waitMs") ?? 1000));
            }
        }
        catch (JsonException ex)
        {
            PluginLog.Warning($"[XTeleport][遥控] 脚本解析失败：{ex.Message}");
        }

        return steps;
    }

    private sealed record ScriptStep(
        string Kind,
        int? TerritoryId,
        Vector3? Position,
        string? TargetName,
        string? Text,
        int WaitMs);

    #endregion

    #region 工具

    private bool TryBuildAccount(out string characterName, out int worldId, out int? territoryId, out string? failure)
    {
        characterName = string.Empty;
        worldId = 0;
        territoryId = null;
        failure = null;

        var account = Plugin.BuildCurrentAccount();
        if (account is null || string.IsNullOrWhiteSpace(account.CharacterName) || account.WorldId is null or <= 0)
        {
            failure = "还没读到角色信息，进游戏后再试。";
            return false;
        }

        characterName = account.CharacterName!;
        worldId = account.WorldId!.Value;
        territoryId = account.TerritoryId;

        if (string.IsNullOrWhiteSpace(Plugin.Configuration.InstallationId))
        {
            failure = "installationId 未初始化，重开插件再试。";
            return false;
        }

        return true;
    }

    private void ApplyRoom(
        string? ownerToken,
        string? memberToken,
        string? code,
        string? name,
        bool isOwner,
        long seq,
        Guid? memberId,
        string characterName,
        DateTimeOffset? expiresAt)
    {
        this.ownerToken = ownerToken;
        this.memberToken = memberToken;
        selfMemberId = memberId;
        selfCharacterName = characterName;
        RoomCode = code;
        RoomName = name;
        IsOwner = isOwner;
        ExpiresAt = expiresAt;
        lastSeq = seq;
        lastExecutedSeq = seq;
        StatusText = $"房间 {code}";
        Members = Array.Empty<RoomMemberDto>();

        // 房主不需要跟随自己；成员延续上次的偏好（默认关，进新房间要自己确认一次）。
        Volatile.Write(ref followEnabled, isOwner ? 0 : (Plugin.Configuration.RoomFollowPreferred ? 1 : 0));
    }

    private void ResetRoomState()
    {
        ownerToken = null;
        memberToken = null;
        selfMemberId = null;
        RoomCode = null;
        RoomName = null;
        IsOwner = false;
        Members = Array.Empty<RoomMemberDto>();
        Leader = null;
        ExpiresAt = null;
        lastSeq = 0;
        lastExecutedSeq = 0;
        StatusText = "未加入房间";
        Volatile.Write(ref followEnabled, 0);
        ScriptRunning = false;
        ScriptStatus = "";
        // 离开/关房后房间已经不在了，再复制邀请文本只会拉人进一个不存在的房间，清掉。
        joinPassword = null;
        Interlocked.Exchange(ref autoCopyPending, 0);
    }

    private static string? DescribeFailure(string status, string? message)
    {
        var text = status switch
        {
            RoomStatuses.FeatureDisabled => "遥控功能未开通，请联系管理员发放。",
            RoomStatuses.Unauthorized => "这台机器还没有完成授权，先在插件里执行 /tpauth refresh。",
            RoomStatuses.RoomsDisabled => "遥控功能暂未开放。",
            RoomStatuses.RoomNotFound => "房间不存在或已经解散。",
            RoomStatuses.WrongPassword => "房间密码不正确。",
            RoomStatuses.RoomRateLimited => "尝试次数过多，请一分钟后再试。",
            RoomStatuses.RoomFull => "房间已满。",
            RoomStatuses.RoomClosed => "房间已经关闭。",
            RoomStatuses.InvalidToken => "房间凭据已失效，请重新加入。",
            RoomStatuses.Kicked => "你已被房主移出房间。",
            RoomStatuses.NotOwner => "只有房主可以执行这个操作。",
            RoomStatuses.WorldMismatch => "房主和你不在同一个服务器，跨服无法联动传送。",
            RoomStatuses.CapacityReached => "服务器房间数量已满，请稍后再试。",
            RoomStatuses.TooManyRooms => "你并存的房间太多了，先关掉/离开一个。",
            RoomStatuses.InvalidRequest => "请求不合法。",
            RoomStatuses.Offline => "连不上房间服务。",
            _ => null
        };

        if (text is null)
            return message;

        return string.IsNullOrWhiteSpace(message) ? text : $"{text}（{message}）";
    }

    private static bool TryReadInt(string json, string name, out int value)
    {
        value = 0;
        try
        {
            using var document = JsonDocument.Parse(json);
            return TryReadInt(document.RootElement, name, out value);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool TryReadInt(JsonElement root, string name, out int value)
    {
        value = 0;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty(name, out var property))
            return false;

        if (property.ValueKind == JsonValueKind.Number && property.TryGetInt32(out var number))
        {
            value = number;
            return true;
        }

        if (property.ValueKind == JsonValueKind.String &&
            int.TryParse(property.GetString(), out var parsed))
        {
            value = parsed;
            return true;
        }

        return false;
    }

    private static bool TryReadPosition(string json, out Vector3 position)
    {
        position = Vector3.Zero;
        try
        {
            using var document = JsonDocument.Parse(json);
            return TryReadPosition(document.RootElement, out position);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool TryReadPosition(JsonElement root, out Vector3 position)
    {
        position = Vector3.Zero;
        if (root.ValueKind != JsonValueKind.Object)
            return false;

        if (!TryReadFloat(root, "x", out var x) || !TryReadFloat(root, "y", out var y) ||
            !TryReadFloat(root, "z", out var z))
            return false;

        position = new Vector3(x, y, z);
        return true;
    }

    private static bool TryReadFloat(JsonElement root, string name, out float value)
    {
        value = 0f;
        if (!root.TryGetProperty(name, out var property) || property.ValueKind != JsonValueKind.Number)
            return false;

        if (property.TryGetSingle(out var single))
        {
            value = single;
            return true;
        }

        if (property.TryGetDouble(out var number))
        {
            value = (float)number;
            return true;
        }

        return false;
    }

    private static bool TryReadString(string json, string name, out string? value)
    {
        value = null;
        try
        {
            using var document = JsonDocument.Parse(json);
            value = ReadString(document.RootElement, name);
            return !string.IsNullOrWhiteSpace(value);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static string? ReadString(JsonElement root, string name)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty(name, out var property))
            return null;

        return property.ValueKind == JsonValueKind.String ? property.GetString() : null;
    }

    private static int? ReadInt(JsonElement root, string name) =>
        TryReadInt(root, name, out var value) ? value : null;

    #endregion

    public void Dispose()
    {
        StopLoop();
        StopScript();
        ResetRoomState();
    }
}
