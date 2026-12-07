#nullable enable

using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Colors;
using Dalamud.Interface.Windowing;
using ECommons.DalamudServices;
using System;
using System.Numerics;
using System.Text.Json;
using System.Threading.Tasks;

namespace Teleport.Windows;

/// <summary>
/// 遥控房间窗口。
///
/// 界面上刻意不藏任何门禁：没开通遥控功能就整页灰掉并写明原因，
/// 成员「跟随车头」是各自的开关，房主看不到也改不了别人的勾选。
/// </summary>
internal class RoomWindow : Window, IDisposable
{
    private readonly RoomController controller;

    private string joinCode = "";
    private string joinPassword = "";
    private string createPassword = "";
    private string roomName = "";
    private string scriptText = "";
    private string announceText = "";
    private string message = "";
    private string inviteBuffer = "";
    private DateTime autoCopiedAt;
    private bool busy;

    public RoomWindow(RoomController controller) : base("遥控房间##XTeleportRoom")
    {
        this.controller = controller;
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(440, 360),
            MaximumSize = new Vector2(float.MaxValue, float.MaxValue)
        };
    }

    public void Dispose() { }

    public override void Draw()
    {
        Tick();

        if (!controller.FeatureEnabled)
        {
            ImGui.TextColored(ImGuiColors.DPSRed, "遥控功能未开通。");
            ImGui.TextWrapped("遥控房间默认对所有人关闭，需要管理员在后台按许可证发放「RemoteControl」功能位后才可用。");
            ImGui.Separator();
            ImGui.TextColored(ImGuiColors.DalamudGrey,
                "这是一个共享服务器带宽的功能，所以默认不发；开通后 /tpauth refresh 一次让功能位生效。");
            return;
        }

        if (!controller.InRoom)
            DrawJoinPanel();
        else
            DrawRoomPanel();

        if (!string.IsNullOrWhiteSpace(message))
        {
            ImGui.Separator();
            ImGui.TextWrapped(message);
        }

        if (!string.IsNullOrWhiteSpace(controller.ScriptStatus))
        {
            ImGui.TextColored(ImGuiColors.DalamudGrey, controller.ScriptStatus);
        }

        ImGui.Separator();
        ImGui.TextColored(ImGuiColors.DalamudGrey, controller.StatusText);
    }

    private static void CopyToClipboard(string label, string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            Svc.Chat.PrintError($"[XTeleport][遥控] 没有可复制的{label}。");
            return;
        }

        ImGui.SetClipboardText(text);
        Svc.Chat.Print($"[XTeleport][遥控] 已复制{label}：{text}");
    }

    private void DrawJoinPanel()    {
        ImGui.TextColored(ImGuiColors.HealerGreen, "创建房间（车头）");
        ImGui.SetNextItemWidth(180);
        ImGui.InputTextWithHint("##roompass", "房间密码（至少 4 位）", ref createPassword, 64);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(140);
        ImGui.InputTextWithHint("##roomname", "房间名（可选）", ref roomName, 32);

        if (ImGui.Button("创建并成为房主", new Vector2(150, 0)))
        {
            if (busy)
                return;

            busy = true;
            Run(async () => await controller.CreateRoomAsync(
                createPassword,
                string.IsNullOrWhiteSpace(roomName) ? null : roomName));
        }

        ImGui.Separator();
        ImGui.TextColored(ImGuiColors.TankBlue, "加入房间（成员）");
        ImGui.SetNextItemWidth(120);
        if (string.IsNullOrEmpty(joinCode) && !string.IsNullOrEmpty(Plugin.Configuration.RoomLastCode))
            joinCode = Plugin.Configuration.RoomLastCode;

        ImGui.InputTextWithHint("##joincode", "房号", ref joinCode, 16);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(160);
        ImGui.InputTextWithHint("##joinpass", "密码", ref joinPassword, 64);

        if (ImGui.Button("加入房间", new Vector2(150, 0)))
        {
            if (busy)
                return;

            busy = true;
            Run(async () => await controller.JoinRoomAsync(joinCode, joinPassword));
        }

        ImGui.Spacing();
        ImGui.TextColored(ImGuiColors.DalamudGrey,
            "提示：房号是 6 位字母数字。加入后可以自己勾「跟随车头」，不勾就只响应房主的集合指令。");
    }

    private void DrawRoomPanel()
    {
        var owner = controller.IsOwner;
        ImGui.TextColored(ImGuiColors.HealerGreen,
            $"房号：{controller.RoomCode}　{(owner ? "（你是房主）" : "（成员）")}");

        if (!string.IsNullOrWhiteSpace(controller.RoomName))
            ImGui.SameLine();
        if (controller.ExpiresAt is { } expiresAt)
            ImGui.TextColored(ImGuiColors.DalamudGrey, $"房间到期：{expiresAt.ToLocalTime():yyyy-MM-dd HH:mm}");

        var following = controller.Following;
        if (ImGui.Checkbox("跟随车头（距离超过 5 米自动跟过去）", ref following))
            controller.SetFollow(following);

        ImGui.Separator();
        DrawInviteBlock(owner);
        DrawCopyableCommands(owner);

        if (owner)
            DrawOwnerActions();
        else
            ImGui.TextColored(ImGuiColors.DalamudGrey, "房主发集合指令时，你会被传送到他身边（同地图才会执行）。");

        ImGui.Separator();
        ImGui.Text("房间成员：");
        DrawMemberList(owner);

        if (owner)
        {
            ImGui.Separator();
            DrawScriptPanel();
        }

        ImGui.Separator();
        if (owner)
        {
            if (ImGui.Button("关闭房间", new Vector2(120, 0)))
            {
                busy = true;
                Run(async () => await controller.CloseRoomAsync());
            }
        }
        else
        {
            if (ImGui.Button("离开房间", new Vector2(120, 0)))
            {
                busy = true;
                Run(async () => await controller.LeaveRoomAsync());
            }
        }
    }

    /// <summary>
    /// 邀请队友：一行只读指令框（可选中复制）+ 两个按钮。
    /// 房主建房、成员加入后都会自动复制一次整段邀请文本，直接粘到 QQ / 游戏聊天即可。
    /// </summary>
    private void DrawInviteBlock(bool owner)
    {
        ImGui.TextColored(ImGuiColors.TankBlue, owner ? "邀请队友（复制后直接粘贴）" : "把这个房间分享给别人");

        inviteBuffer = controller.JoinCommandText ?? "";
        ImGui.SetNextItemWidth(250);
        ImGui.InputText("##inviteCommand", ref inviteBuffer, 160, ImGuiInputTextFlags.ReadOnly);
        ImGui.SameLine();
        if (ImGui.Button("复制加入指令##copyJoin"))
            CopyToClipboard("加入指令", controller.JoinCommandText);

        ImGui.SameLine();
        if (ImGui.Button("复制邀请文本##copyInvite"))
            CopyToClipboard("邀请文本", controller.InviteText);

        if ((DateTime.Now - autoCopiedAt).TotalSeconds < 8)
            ImGui.TextColored(ImGuiColors.HealerGreen,
                "邀请文本已自动复制到剪贴板，直接粘到 QQ / 游戏聊天里发出去就行。");
        else
            ImGui.TextColored(ImGuiColors.DalamudGrey,
                "「邀请文本」含房号、密码和用法说明；上面的输入框也能直接选中复制。");
    }

    /// <summary>命令速查：每条都能一键复制，避免手打出错。</summary>
    private void DrawCopyableCommands(bool owner)
    {
        ImGui.TextColored(ImGuiColors.TankBlue, "常用命令（点「复制」再到聊天框粘贴）");

        if (owner)
        {
            DrawCommandRow("全员集合到我身边", $"{RoomController.CommandName} gather");
            DrawCommandRow("停止跟随 / 中止脚本", $"{RoomController.CommandName} stop");
            DrawCommandRow("查看房间状态", $"{RoomController.CommandName} status");
            DrawCommandRow("关闭房间", $"{RoomController.CommandName} close");
        }
        else
        {
            DrawCommandRow("开始跟随车头", $"{RoomController.CommandName} follow on");
            DrawCommandRow("取消跟随", $"{RoomController.CommandName} follow off");
            DrawCommandRow("查看房间状态", $"{RoomController.CommandName} status");
            DrawCommandRow("离开房间", $"{RoomController.CommandName} leave");
        }

        // 游戏宏里写这一行：副本里按一下就让全房间集合（只认房主自己发的）。
        DrawCommandRow("写进游戏宏：一键集合", $"/p {Plugin.Configuration.RoomChatTriggerKeyword}");

        // 不进窗口也能复制：聊天栏打这一行，邀请文本就会进剪贴板。
        DrawCommandRow("随时把邀请文本放进剪贴板", $"{RoomController.CommandName} invite");
    }

    private static void DrawCommandRow(string description, string command)
    {
        ImGui.TextUnformatted(command);
        ImGui.SameLine(200f);
        if (ImGui.SmallButton($"复制##copy-{command}"))
            CopyToClipboard(description, command);
        ImGui.SameLine();
        ImGui.TextColored(ImGuiColors.DalamudGrey, description);
    }

    /// <summary>
    /// 插件每帧调用（窗口关着也跑）：把刚建房 / 刚加入的邀请文本塞进剪贴板。
    /// ImGui 的剪贴板只能在 UI 线程碰，所以异步流程里只置标记，到这里才落地。
    /// </summary>
    public void Tick()
    {
        if (!controller.ConsumeAutoCopy())
            return;

        var text = controller.InviteText;
        if (string.IsNullOrWhiteSpace(text))
            return;

        ImGui.SetClipboardText(text);
        autoCopiedAt = DateTime.Now;
    }

    private void DrawOwnerActions()
    {        if (ImGui.Button("集合：全员到我身边", new Vector2(180, 0)))
        {
            busy = true;
            Run(async () => await controller.SendGatherAsync());
        }

        ImGui.SameLine();
        if (ImGui.Button("停止跟随/脚本", new Vector2(140, 0)))
        {
            busy = true;
            Run(async () => await controller.SendStopAsync());
        }

        ImGui.SetNextItemWidth(220);
        ImGui.InputTextWithHint("##announce", "给成员发一句提示", ref announceText, 120);
        ImGui.SameLine();
        if (ImGui.Button("发送##announce"))
        {
            var text = announceText;
            busy = true;
            Run(async () => await controller.SendAnnounceAsync(text));
        }

        ImGui.TextColored(ImGuiColors.DalamudGrey,
            "宏命令：/tproom gather，或在任意频道发 !xtp gather（仅房主自己发的话会被识别）。");
    }

    private void DrawMemberList(bool owner)
    {
        var members = controller.Members;
        if (members.Length == 0)
        {
            ImGui.TextColored(ImGuiColors.DalamudGrey, "还没有同步到成员列表。");
            return;
        }

        foreach (var member in members)
        {
            var marker = member.IsOwner ? "[房主] " : "";
            var online = member.Online ? "" : "（离线）";
            var following = member.Following ? "  ← 跟随中" : "";
            ImGui.TextUnformatted($"{marker}{member.CharacterName}{online}{following}");

            if (owner && !member.IsOwner && member.MemberId != Guid.Empty)
            {
                ImGui.SameLine();
                if (ImGui.SmallButton($"移出##kick-{member.MemberId}"))
                {
                    var id = member.MemberId;
                    busy = true;
                    Run(async () => await controller.KickAsync(id));
                }
            }
        }
    }

    private void DrawScriptPanel()
    {
        ImGui.TextColored(ImGuiColors.TankBlue, "自动化 TP 脚本（成员本地执行）");
        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextMultiline("##script", ref scriptText, 8000, new Vector2(-1, 90));

        if (ImGui.Button("发送脚本", new Vector2(120, 0)))
        {
            var payload = scriptText;
            busy = true;
            Run(async () => await controller.SendScriptAsync(payload));
        }

        ImGui.SameLine();
        if (ImGui.Button("插入示例", new Vector2(100, 0)))
            scriptText = BuildSampleScript();

        ImGui.SameLine();
        if (ImGui.Button("把当前坐标设为一步", new Vector2(160, 0)))
            scriptText = AppendCurrentPositionStep(scriptText);

        ImGui.TextColored(ImGuiColors.DalamudGrey,
            "支持步骤：tp / tp_member / wait / chat / stop。每条 TP 之间强制间隔 2 秒，最多 64 步、总时长 120 秒。");
    }

    private static string BuildSampleScript()
    {
        var territory = (int)Svc.ClientState.TerritoryType;
        var script = new
        {
            steps = new object[]
            {
                new { kind = "chat", text = "准备传送" },
                new { kind = "tp", territoryId = territory, x = 100.0, y = 0.0, z = 100.0 },
                new { kind = "wait", ms = 2000 },
                new { kind = "tp_member", characterName = "队友名字" }
            }
        };

        return JsonSerializer.Serialize(script, new JsonSerializerOptions { WriteIndented = true });
    }

    private static string AppendCurrentPositionStep(string existing)
    {
        var player = StaticUtils.LocalPlayer;
        if (player is null)
            return existing;

        var step = JsonSerializer.Serialize(new
        {
            kind = "tp",
            territoryId = (int)Svc.ClientState.TerritoryType,
            x = player.Position.X,
            y = player.Position.Y,
            z = player.Position.Z
        });

        return string.IsNullOrWhiteSpace(existing) ? $"[{step}]" : $"{existing.TrimEnd()}\n{step}";
    }

    private void Run(Func<Task<string?>> action)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                message = "处理中…";
                var error = await action().ConfigureAwait(false);
                message = error ?? "";
            }
            catch (Exception ex)
            {
                message = $"操作失败：{ex.Message}";
            }
            finally
            {
                busy = false;
            }
        });
    }
}
