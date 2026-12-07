using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Colors;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Windowing;
using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using Lumina.Excel.Sheets;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;

namespace Teleport.Windows;

public sealed class QuickTPWindow : Window, IDisposable
{
    private const float FlagCommandDiveTpDistance = 10f;

    private enum PanelPage
    {
        Position,
        SavedPoints,
        MapMarkers,
        Quests,
        Targets,
        Commands
    }

    private enum SavedPointsView
    {
        Current,
        All
    }

    private readonly Plugin plugin;
    private readonly Configuration config;
    private readonly QuickTeleportMarkerScanner markerScanner;
    private readonly Dictionary<uint, ISharedImmediateTexture?> markerIconCache = new();

    private PanelPage selectedPage = PanelPage.Position;
    private Vector3 manualPosition;
    private Vector3 lastPosition;
    private bool hasLastPosition;
    private string listFilter = string.Empty;
    private string allListsFilter = string.Empty;
    private string markerFilter = string.Empty;
    private string commandFilter = string.Empty;
    private SavedPointsView? requestedSavedPointsView;
    private uint? pendingDeleteListMapId;
    private bool openDeleteListPopup;
    private bool pendingConfigSave;
    private long pendingConfigSaveAt;

    public QuickTPWindow(Plugin plugin)
        : base("快捷传送面板###XTeleportQuickTeleportPanel")
    {
        this.plugin = plugin;
        config = Plugin.Configuration;
        markerScanner = new QuickTeleportMarkerScanner();

        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(720f, 480f),
            MaximumSize = new Vector2(float.MaxValue, float.MaxValue)
        };
    }

    public void Dispose()
    {
        FlushPendingConfigSave(force: true);
        markerScanner.Dispose();
    }

    public override void Draw()
    {
        FlushPendingConfigSave();
        var player = StaticUtils.LocalPlayer;
        if (player is null)
        {
            ImGui.TextDisabled("当前没有可用角色。");
            return;
        }

        DrawHeader(player.Position);
        ImGui.Separator();
        ImGui.Spacing();

        const ImGuiTableFlags layoutFlags = ImGuiTableFlags.SizingFixedFit |
                                                ImGuiTableFlags.BordersInnerV;
        if (!ImGui.BeginTable("QuickTeleportPanelLayout", 2, layoutFlags))
            return;

        ImGui.TableSetupColumn("Navigation", ImGuiTableColumnFlags.WidthFixed, 150f);
        ImGui.TableSetupColumn("Content", ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        DrawNavigation();
        ImGui.TableNextColumn();

        switch (selectedPage)
        {
            case PanelPage.Position:
                DrawPositionPage(player.Position);
                break;
            case PanelPage.SavedPoints:
                DrawSavedPointsPage();
                break;
            case PanelPage.MapMarkers:
                DrawMarkerPage(false);
                break;
            case PanelPage.Quests:
                DrawMarkerPage(true);
                break;
            case PanelPage.Targets:
                DrawTargetsPage();
                break;
            case PanelPage.Commands:
                DrawCommandsPage();
                break;
        }

        ImGui.EndTable();
    }

    internal void TogglePanel()
    {
        IsOpen = !IsOpen;
    }

    internal void OpenPage(string page)
    {
        PanelPage? requestedPage = page.Trim().ToLowerInvariant() switch
        {
            "pos" or "position" or "坐标" => PanelPage.Position,
            "list" or "saved" or "point" or "列表" => PanelPage.SavedPoints,
            "map" or "marker" or "地图" => PanelPage.MapMarkers,
            "quest" or "active" or "currentquest" or "activequest" or "任务" or "当前任务" => PanelPage.Quests,
            "target" or "targets" or "目标" => PanelPage.Targets,
            "commands" or "command" or "cmd" or "help" or "命令" => PanelPage.Commands,
            _ => null
        };

        if (!requestedPage.HasValue)
        {
            Svc.Chat.PrintError("未知快捷面板页面，支持 pos/list/map/quest/target/commands。");
            return;
        }

        selectedPage = requestedPage.Value;
        if (selectedPage == PanelPage.SavedPoints)
            requestedSavedPointsView = SavedPointsView.Current;

        IsOpen = true;
        BringToFront();
    }

    internal void OpenSavedPointsPage(bool showAll)
    {
        selectedPage = PanelPage.SavedPoints;
        requestedSavedPointsView = showAll ? SavedPointsView.All : SavedPointsView.Current;
        IsOpen = true;
        BringToFront();
    }

    private void DrawHeader(Vector3 playerPosition)
    {
        var territoryId = Svc.ClientState.TerritoryType;
        ImGui.TextColored(ImGuiColors.TankBlue, GetTerritoryName(territoryId));
        ImGui.SameLine();
        ImGui.TextDisabled($"#{territoryId}");
        ImGui.SameLine();
        ImGui.TextDisabled($"X {playerPosition.X:F2}  Y {playerPosition.Y:F2}  Z {playerPosition.Z:F2}");

        var autoOpen = config.UseQuickTp;
        if (ImGui.Checkbox("自动显示", ref autoOpen))
        {
            config.UseQuickTp = autoOpen;
            config.Save();
        }

        var currentList = GetCurrentList();
        if (currentList is not null)
        {
            ImGui.SameLine();
            var autoOpenHere = currentList.UseQuickWindow;
            if (ImGui.Checkbox("本地图自动显示", ref autoOpenHere))
            {
                currentList.UseQuickWindow = autoOpenHere;
                config.Save();
            }
        }

        ImGui.SameLine();
        var hideCoordinates = config.HideXYZ;
        if (ImGui.Checkbox("隐藏列表坐标", ref hideCoordinates))
        {
            config.HideXYZ = hideCoordinates;
            config.Save();
        }

        ImGui.SameLine();
        var useDivePacket = config.UseDivePacketTpInQuickWindow;
        if (ImGui.Checkbox("智能潜水TP", ref useDivePacket))
        {
            if (useDivePacket && !Plugin.AllowsDiveTp)
            {
                Svc.Chat.PrintError("智能潜水TP当前未开通（需要码2，或云端授权里的「潜水传送包」功能）。");
                useDivePacket = false;
            }

            config.UseDivePacketTpInQuickWindow = useDivePacket;
            config.Save();
        }
    }

    private void DrawNavigation()
    {
        DrawNavigationButton(PanelPage.Position, "坐标传送");
        DrawNavigationButton(PanelPage.SavedPoints, "传送列表");
        DrawNavigationButton(PanelPage.MapMarkers, "地图标记");
        DrawNavigationButton(PanelPage.Quests, "当前任务");
        DrawNavigationButton(PanelPage.Targets, "标记与队伍");
        DrawNavigationButton(PanelPage.Commands, "命令说明");

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        var width = ImGui.GetContentRegionAvail().X;
        if (ImGui.Button("主界面", new Vector2(width, 0f)))
            plugin.DrawMain();

        if (ImGui.Button("全部列表", new Vector2(width, 0f)))
            plugin.DrawList();

        if (ImGui.Button("设置", new Vector2(width, 0f)))
            plugin.DrawConfigUI();
    }

    private void DrawNavigationButton(PanelPage page, string label)
    {
        var selected = selectedPage == page;
        if (selected)
            ImGui.PushStyleColor(ImGuiCol.Button, ImGuiColors.TankBlue);

        if (ImGui.Button(label, new Vector2(ImGui.GetContentRegionAvail().X, 38f)))
            selectedPage = page;

        if (selected)
            ImGui.PopStyleColor();
    }

    private void DrawPositionPage(Vector3 playerPosition)
    {
        DrawSectionTitle("快速目标");

        var buttonWidth = Math.Max(80f, (ImGui.GetContentRegionAvail().X - ImGui.GetStyle().ItemSpacing.X * 3f) / 4f);
        if (ImGui.Button("地图旗标", new Vector2(buttonWidth, 0f)))
            TeleportToFlag();

        ImGui.SameLine();
        if (ImGui.Button("鼠标位置", new Vector2(buttonWidth, 0f)))
            TeleportToMouse();

        ImGui.SameLine();
        if (ImGui.Button("当前目标", new Vector2(buttonWidth, 0f)))
            TeleportToTarget();

        ImGui.SameLine();
        if (ImGui.Button("贴近地面", new Vector2(buttonWidth, 0f)))
            TeleportToGround();

        ImGui.Spacing();
        DrawSectionTitle("坐标输入");
        ImGui.SetNextItemWidth(Math.Min(360f, ImGui.GetContentRegionAvail().X));
        ImGui.InputFloat3("目标坐标", ref manualPosition);
        if (ImGui.Button("传送到坐标"))
            TeleportTo(manualPosition);

        ImGui.SameLine();
        if (ImGui.Button("填入当前位置"))
            manualPosition = playerPosition;

        if (hasLastPosition)
        {
            ImGui.SameLine();
            if (ImGui.Button("返回上一个位置"))
                TeleportTo(lastPosition, rememberCurrentPosition: false);
        }

        ImGui.Spacing();
        DrawSectionTitle("轴向偏移");

        var offset = config.QuickTpOffsetDistance;
        ImGui.SetNextItemWidth(150f);
        if (ImGui.InputFloat("偏移步长", ref offset, 0.5f, 5f, "%.1f"))
        {
            config.QuickTpOffsetDistance = Math.Clamp(Math.Abs(offset), 0.1f, 1000f);
            config.Save();
        }

        DrawOffsetAxis("X", Vector3.UnitX, playerPosition);
        DrawOffsetAxis("Y", Vector3.UnitY, playerPosition);
        DrawOffsetAxis("Z", Vector3.UnitZ, playerPosition);

        ImGui.Spacing();
        DrawSectionTitle("保存到当前地图");
        if (ImGui.Button("添加当前位置"))
            AddPoint("当前位置", playerPosition);

        ImGui.SameLine();
        if (ImGui.Button("添加鼠标位置"))
            AddMousePoint();
    }

    private void DrawOffsetAxis(string axis, Vector3 direction, Vector3 playerPosition)
    {
        var delta = config.QuickTpOffsetDistance;
        ImGui.TextDisabled(axis);
        ImGui.SameLine(28f);
        if (ImGui.Button($"-{delta:0.#}##Offset{axis}Minus", new Vector2(90f, 0f)))
            TeleportTo(playerPosition - direction * delta);

        ImGui.SameLine();
        if (ImGui.Button($"+{delta:0.#}##Offset{axis}Plus", new Vector2(90f, 0f)))
            TeleportTo(playerPosition + direction * delta);
    }

    private void DrawSavedPointsPage()
    {
        DrawSectionTitle("传送列表");
        if (!ImGui.BeginTabBar("QuickTeleportSavedPointsViews"))
            return;

        var currentFlags = requestedSavedPointsView == SavedPointsView.Current
            ? ImGuiTabItemFlags.SetSelected
            : ImGuiTabItemFlags.None;
        if (ImGui.BeginTabItem("当前地图", currentFlags))
        {
            DrawCurrentSavedPointsPage();
            ImGui.EndTabItem();
        }

        var allFlags = requestedSavedPointsView == SavedPointsView.All
            ? ImGuiTabItemFlags.SetSelected
            : ImGuiTabItemFlags.None;
        if (ImGui.BeginTabItem("全部地图", allFlags))
        {
            DrawAllSavedPointsPage();
            ImGui.EndTabItem();
        }

        ImGui.EndTabBar();
        requestedSavedPointsView = null;
    }

    private void DrawCurrentSavedPointsPage()
    {
        var territoryId = Svc.ClientState.TerritoryType;
        ImGui.TextColored(ImGuiColors.TankBlue, GetTerritoryName(territoryId));
        ImGui.SameLine();
        ImGui.TextDisabled($"#{territoryId}");

        var list = GetCurrentList();
        if (list is null)
        {
            ImGui.TextDisabled("当前地图还没有传送列表。");
            if (ImGui.Button("创建当前地图列表"))
            {
                list = EnsureCurrentList();
                list.UseQuickWindow = true;
                config.Save();
            }

            if (list is null)
                return;
        }

        if (ImGui.Button("添加当前位置"))
            AddPoint("当前位置", StaticUtils.LocalPlayer!.Position);

        ImGui.SameLine();
        if (ImGui.Button("添加鼠标位置"))
            AddMousePoint();

        ImGui.SameLine();
        if (ImGui.Button("添加空白"))
        {
            list.TPs.Add(new TP());
            config.Save();
        }

        ImGui.SameLine();
        if (ImGui.Button("导出"))
            ImGui.SetClipboardText(list.ToJson());

        ImGui.SameLine();
        if (ImGui.Button("导入"))
            ImportCurrentList();

        ImGui.SetNextItemWidth(280f);
        ImGui.InputText("筛选", ref listFilter, 128);
        DrawTeleportPointTable(
            list,
            "CurrentTerritoryTeleportList",
            canTeleport: true,
            editableCoordinates: !config.HideXYZ,
            listFilter);
    }

    private void DrawAllSavedPointsPage()
    {
        config.TPLists ??= new List<TPList>();
        config.TPLists.RemoveAll(static configuredList => configuredList is null);
        foreach (var configuredList in config.TPLists)
            configuredList.TPs ??= new List<TP>();

        var territoryId = Svc.ClientState.TerritoryType;
        var hasCurrentList = config.TPLists.Any(list => list is not null && list.MapId == territoryId);
        if (hasCurrentList)
            ImGui.BeginDisabled();

        if (ImGui.Button("添加当前地图"))
        {
            config.TPLists.Add(new TPList(territoryId));
            config.Save();
        }

        if (hasCurrentList)
            ImGui.EndDisabled();

        ImGui.SameLine();
        if (ImGui.Button("从剪贴板导入"))
            ImportAnyList();

        ImGui.SameLine();
        ImGui.TextDisabled($"共 {config.TPLists.Count} 个地图列表");

        ImGui.SetNextItemWidth(300f);
        ImGui.InputText("筛选地图##AllListsFilter", ref allListsFilter, 128);
        ImGui.SameLine();
        if (!string.IsNullOrWhiteSpace(allListsFilter) && ImGui.SmallButton("清空##AllListsFilterClear"))
            allListsFilter = string.Empty;
        ImGui.Separator();

        if (config.TPLists.Count == 0)
        {
            ImGui.TextDisabled("还没有任何传送列表。");
            DrawDeleteListPopup();
            return;
        }

        var visibleLists = config.TPLists
            .Select((list, index) => new
            {
                List = list,
                Index = index,
                Name = string.IsNullOrWhiteSpace(list.MapName) ? GetTerritoryName(list.MapId) : list.MapName
            })
            .Where(item => string.IsNullOrWhiteSpace(allListsFilter) ||
                          item.Name.Contains(allListsFilter, StringComparison.OrdinalIgnoreCase) ||
                          item.List.MapId.ToString().Contains(allListsFilter, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        var orderChanged = false;
        var hasVisibleList = visibleLists.Length > 0;
        if (ImGui.BeginChild("AllTeleportLists", new Vector2(0f, ImGui.GetContentRegionAvail().Y), false))
        {
            if (visibleLists.Length > 0 && visibleLists.Length < config.TPLists.Count)
                ImGui.TextDisabled($"筛选结果：{visibleLists.Length} / {config.TPLists.Count} 个地图列表");

            foreach (var item in visibleLists)
            {
                var list = item.List;
                var index = item.Index;
                var mapName = item.Name;
                list.TPs ??= new List<TP>();

                var isCurrent = list.MapId == territoryId;
                ImGui.PushID($"TeleportList{list.MapId}");
                ImGui.PushStyleColor(
                    ImGuiCol.Header,
                    isCurrent ? ImGuiColors.HealerGreen : ImGuiColors.ParsedGrey);
                var expanded = ImGui.CollapsingHeader(
                    $"{(isCurrent ? "当前 -> " : string.Empty)}{mapName}  #{list.MapId}  ({list.TPs.Count})###MapListHeader");
                ImGui.PopStyleColor();

                if (expanded)
                {
                    var autoOpenHere = list.UseQuickWindow;
                    if (ImGui.Checkbox("本地图自动显示", ref autoOpenHere))
                    {
                        list.UseQuickWindow = autoOpenHere;
                        config.Save();
                    }

                    ImGui.SameLine();
                    if (ImGui.Button("添加空白"))
                    {
                        list.TPs.Add(new TP());
                        config.Save();
                    }

                    if (isCurrent)
                    {
                        ImGui.SameLine();
                        if (ImGui.Button("添加当前位置"))
                        {
                            list.TPs.Add(new TP("当前位置", StaticUtils.LocalPlayer!.Position));
                            config.Save();
                        }

                        ImGui.SameLine();
                        if (ImGui.Button("添加鼠标位置"))
                        {
                            if (TryGetMousePosition(out var mousePosition))
                            {
                                list.TPs.Add(new TP("鼠标位置", mousePosition));
                                config.Save();
                            }
                            else
                            {
                                Svc.Chat.PrintError("鼠标当前没有指向可用的世界位置。");
                            }
                        }
                    }

                    ImGui.SameLine();
                    if (ImGui.Button("导出"))
                        ImGui.SetClipboardText(list.ToJson());

                    if (index == 0)
                        ImGui.BeginDisabled();
                    if (ImGui.Button("上移"))
                    {
                        (config.TPLists[index - 1], config.TPLists[index]) =
                            (config.TPLists[index], config.TPLists[index - 1]);
                        config.Save();
                        orderChanged = true;
                    }
                    if (index == 0)
                        ImGui.EndDisabled();

                    ImGui.SameLine();
                    if (index >= config.TPLists.Count - 1)
                        ImGui.BeginDisabled();
                    if (ImGui.Button("下移"))
                    {
                        (config.TPLists[index + 1], config.TPLists[index]) =
                            (config.TPLists[index], config.TPLists[index + 1]);
                        config.Save();
                        orderChanged = true;
                    }
                    if (index >= config.TPLists.Count - 1)
                        ImGui.EndDisabled();

                    ImGui.SameLine();
                    if (ImGui.Button("删除地图列表"))
                    {
                        pendingDeleteListMapId = list.MapId;
                        openDeleteListPopup = true;
                    }

                    ImGui.Separator();
                    DrawTeleportPointTable(
                        list,
                        "AllTerritoriesTeleportPoints",
                        canTeleport: isCurrent,
                        editableCoordinates: true,
                        filter: string.Empty);
                }

                ImGui.PopID();
                if (orderChanged)
                    break;
            }

            if (!hasVisibleList)
                ImGui.TextDisabled("没有匹配的地图列表。");
        }
        ImGui.EndChild();

        DrawDeleteListPopup();
    }

    private void DrawTeleportPointTable(
        TPList list,
        string tableId,
        bool canTeleport,
        bool editableCoordinates,
        string filter)
    {
        list.TPs ??= new List<TP>();
        if (list.TPs.Count == 0)
        {
            ImGui.TextDisabled("此地图还没有传送点。");
            return;
        }

        var tableFlags = ImGuiTableFlags.RowBg |
                         ImGuiTableFlags.BordersInnerH |
                         ImGuiTableFlags.SizingStretchProp;
        if (!ImGui.BeginTable(tableId, 5, tableFlags))
            return;

        ImGui.TableSetupColumn("序号", ImGuiTableColumnFlags.WidthFixed, 48f);
        ImGui.TableSetupColumn("名称", ImGuiTableColumnFlags.WidthStretch, 1.2f);
        ImGui.TableSetupColumn("坐标", ImGuiTableColumnFlags.WidthStretch, 1.4f);
        ImGui.TableSetupColumn("传送", ImGuiTableColumnFlags.WidthFixed, 72f);
        ImGui.TableSetupColumn("管理", ImGuiTableColumnFlags.WidthFixed, 122f);
        ImGui.TableHeadersRow();

        var visiblePoints = list.TPs
            .Select((point, index) => new { Point = point, Index = index })
            .Where(item => item.Point is not null &&
                           (string.IsNullOrWhiteSpace(filter) ||
                            (item.Point.Name ?? string.Empty).Contains(filter, StringComparison.OrdinalIgnoreCase)))
            .ToArray();
        var deleteRequested = false;
        var clipper = new ImGuiListClipper();
        clipper.Begin(visiblePoints.Length);
        while (clipper.Step())
        {
            for (var visiblePosition = clipper.DisplayStart; visiblePosition < clipper.DisplayEnd; visiblePosition++)
            {
                var item = visiblePoints[visiblePosition];
                var point = item.Point;
                var index = item.Index;

                ImGui.PushID(index);
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.TextDisabled((visiblePosition + 1).ToString());

                ImGui.TableNextColumn();
                var name = point.Name;
                ImGui.SetNextItemWidth(-1f);
                if (ImGui.InputText("##PointName", ref name, 256))
                {
                    point.Name = name;
                    MarkConfigDirty();
                }

                ImGui.TableNextColumn();
                var position = point.GetPos();
                if (editableCoordinates)
                {
                    ImGui.SetNextItemWidth(-1f);
                    if (ImGui.InputFloat3("##PointPosition", ref position))
                    {
                        point.X = position.X;
                        point.Y = position.Y;
                        point.Z = position.Z;
                        MarkConfigDirty();
                    }
                }
                else
                {
                    ImGui.TextUnformatted($"{position.X:F2}, {position.Y:F2}, {position.Z:F2}");
                }

                ImGui.TableNextColumn();
                if (!canTeleport)
                    ImGui.BeginDisabled();
                if (ImGui.Button("传送", new Vector2(-1f, 0f)))
                    TeleportTo(point.GetPos());
                if (!canTeleport)
                    ImGui.EndDisabled();

                ImGui.TableNextColumn();
                if (ImGui.SmallButton("↑") && index > 0)
                {
                    (list.TPs[index - 1], list.TPs[index]) = (list.TPs[index], list.TPs[index - 1]);
                    config.Save();
                }

                ImGui.SameLine();
                if (ImGui.SmallButton("↓") && index < list.TPs.Count - 1)
                {
                    (list.TPs[index + 1], list.TPs[index]) = (list.TPs[index], list.TPs[index + 1]);
                    config.Save();
                }

                ImGui.SameLine();
                if (ImGui.SmallButton("删除"))
                {
                    list.TPs.RemoveAt(index);
                    config.Save();
                    deleteRequested = true;
                }

                ImGui.PopID();
                if (deleteRequested)
                    break;
            }

            if (deleteRequested)
                break;
        }
        clipper.End();

        ImGui.EndTable();
    }

    private void DrawDeleteListPopup()
    {
        const string popupId = "确认删除地图列表###DeleteTeleportList";
        if (openDeleteListPopup)
        {
            ImGui.OpenPopup(popupId);
            openDeleteListPopup = false;
        }

        if (!ImGui.BeginPopup(popupId))
            return;

        var list = pendingDeleteListMapId.HasValue
            ? config.TPLists.FirstOrDefault(item => item.MapId == pendingDeleteListMapId.Value)
            : null;
        if (list is null)
        {
            ImGui.TextDisabled("待删除的地图列表已不存在。");
            if (ImGui.Button("关闭"))
                ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
            return;
        }

        var mapName = string.IsNullOrWhiteSpace(list.MapName) ? GetTerritoryName(list.MapId) : list.MapName;
        ImGui.TextWrapped($"确认删除 {mapName} #{list.MapId} 及其中 {list.TPs.Count} 个传送点？");
        if (ImGui.Button("确认删除"))
        {
            config.TPLists.Remove(list);
            config.Save();
            pendingDeleteListMapId = null;
            ImGui.CloseCurrentPopup();
        }

        ImGui.SameLine();
        if (ImGui.Button("取消"))
        {
            pendingDeleteListMapId = null;
            ImGui.CloseCurrentPopup();
        }

        ImGui.EndPopup();
    }

    private void DrawTargetsPage()
    {
        DrawSectionTitle("场地标点");
        var waymarks = new[] { "A", "B", "C", "D", "1", "2", "3", "4" };
        for (var index = 0; index < waymarks.Length; index++)
        {
            if (index > 0)
                ImGui.SameLine();

            var waymark = waymarks[index];
            var position = Vector3.Zero;
            var exists = StaticUtils.TryGetWayMarkPos(waymark, ref position);
            if (!exists)
                ImGui.PushStyleVar(ImGuiStyleVar.Alpha, 0.45f);

            if (ImGui.Button($"{waymark}##Waymark", new Vector2(44f, 0f)) && exists)
                TeleportTo(position);

            if (!exists)
                ImGui.PopStyleVar();
        }

        ImGui.Spacing();
        DrawSectionTitle("当前目标");
        var target = StaticUtils.CurrentTarget;
        if (target is null)
        {
            ImGui.TextDisabled("未选择目标。");
        }
        else
        {
            DrawTargetRow(target.Name.TextValue, target.Position, target.ObjectKind.ToString(), "CurrentTarget");
        }

        ImGui.Spacing();
        DrawSectionTitle("小队成员");
        var members = StaticUtils.GetPartyMembersByVisualOrder();
        if (members.Count == 0)
        {
            ImGui.TextDisabled("当前没有可用的小队成员位置。");
            return;
        }

        foreach (var (uiIndex, member) in members)
        {
            if (member.ContentId == StaticUtils.LocalContentId)
                continue;

            DrawTargetRow(member.Name.TextValue, member.Position, $"队伍位置 {uiIndex + 1}", $"Party{uiIndex}");
        }
    }

    private void DrawMarkerPage(bool quests)
    {
        markerScanner.RefreshIfNeeded();
        var markers = quests ? markerScanner.QuestMarkers : markerScanner.MapMarkers;

        DrawSectionTitle(quests ? "当前任务" : "地图标记");
        if (ImGui.Button("刷新"))
        {
            markerScanner.RefreshIfNeeded(true);
            markers = quests ? markerScanner.QuestMarkers : markerScanner.MapMarkers;
        }

        ImGui.SameLine();
        ImGui.TextDisabled($"已扫描 {markers.Count} 个");

        if (quests && markerScanner.IsQuestTeleportRunning)
        {
            ImGui.SameLine();
            var remainingSeconds = markerScanner.PendingInteractionRemainingMilliseconds / 1000f;
            ImGui.TextColored(
                ImGuiColors.HealerGreen,
                remainingSeconds > 0f
                    ? $"执行中：{markerScanner.PendingInteractionName}（交互窗口 {remainingSeconds:F1}s）"
                    : $"执行中：{markerScanner.PendingInteractionName}（前往目标点）");
            ImGui.SameLine();
            if (ImGui.SmallButton("取消任务传送"))
                CancelPendingOperation();
        }

        if (!string.IsNullOrEmpty(markerScanner.LastScanError))
            ImGui.TextColored(ImGuiColors.DalamudRed, $"扫描失败：{markerScanner.LastScanError}");

        ImGui.SetNextItemWidth(300f);
        ImGui.InputText("筛选##MarkerFilter", ref markerFilter, 128);
        ImGui.SameLine();
        if (!string.IsNullOrWhiteSpace(markerFilter) && ImGui.SmallButton("清空##MarkerFilterClear"))
            markerFilter = string.Empty;

        var visibleMarkers = markers.Where(MarkerMatchesFilter).ToArray();
        if (quests)
        {
            ImGui.SameLine();
            if (ImGui.Button("最近可交互对象"))
                StartNearestQuestTeleport();
        }

        if (markers.Count == 0)
        {
            ImGui.TextDisabled(quests
                ? "当前没有扫描到可传送的进行中任务目标。"
                : "当前没有扫描到可用地图标记。");
            return;
        }

        if (visibleMarkers.Length != markers.Count)
            ImGui.TextDisabled($"筛选结果：{visibleMarkers.Length} 个");
        if (visibleMarkers.Length == 0)
        {
            ImGui.TextDisabled("没有匹配的标记。");
            return;
        }

        var tableFlags = ImGuiTableFlags.RowBg |
                         ImGuiTableFlags.BordersInnerH |
                         ImGuiTableFlags.SizingStretchProp |
                         ImGuiTableFlags.ScrollY;
        if (!ImGui.BeginTable(
                quests ? "QuickTeleportQuestMarkers" : "QuickTeleportMapMarkers",
                4,
                tableFlags,
                new Vector2(0f, ImGui.GetContentRegionAvail().Y)))
            return;

        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn("序号", ImGuiTableColumnFlags.WidthFixed, 48f);
        ImGui.TableSetupColumn("标记", ImGuiTableColumnFlags.WidthStretch, 1.4f);
        ImGui.TableSetupColumn("位置", ImGuiTableColumnFlags.WidthStretch, 1.1f);
        ImGui.TableSetupColumn(
            quests ? "任务操作" : "传送",
            ImGuiTableColumnFlags.WidthFixed,
            quests ? 112f : 76f);
        ImGui.TableHeadersRow();

        var playerPosition = StaticUtils.LocalPlayer?.Position ?? Vector3.Zero;
        for (var index = 0; index < visibleMarkers.Length; index++)
        {
            var marker = visibleMarkers[index];

            ImGui.PushID(index);
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TextDisabled((index + 1).ToString());
            ImGui.TableNextColumn();
            var markerIcon = GetMarkerIcon(marker.IconId);
            if (markerIcon is not null && markerIcon.TryGetWrap(out var markerTexture, out _) && markerTexture is not null)
            {
                ImGui.Image(markerTexture.Handle, new Vector2(24f, 24f));
                ImGui.SameLine();
            }
            ImGui.TextUnformatted(marker.Name);
            ImGui.TextDisabled($"{marker.Source}  图标 #{marker.IconId}");
            if (!string.IsNullOrWhiteSpace(marker.ExtraInfo))
                ImGui.TextDisabled(marker.ExtraInfo);

            ImGui.TableNextColumn();
            ImGui.TextUnformatted($"{marker.Position.X:F2}, {marker.Position.Y:F2}, {marker.Position.Z:F2}");
            var distance = Vector3.Distance(playerPosition, marker.Position);
            ImGui.TextDisabled($"距离 {distance:F1}m  半径 {marker.Radius:F1}m");
            if (!marker.IsYAxisCorrect)
                ImGui.TextColored(ImGuiColors.DalamudYellow, "高度沿用当前位置");

            ImGui.TableNextColumn();
            if (quests)
            {
                var occupied = QuickTeleportMarkerScanner.IsOccupiedInEvent;
                if (occupied)
                    ImGui.BeginDisabled();
                if (ImGui.Button("传送并交互", new Vector2(-1f, 0f)))
                    StartQuestTeleport(marker);
                if (occupied)
                    ImGui.EndDisabled();
            }
            else if (ImGui.Button("传送", new Vector2(-1f, 0f)))
                TeleportTo(marker.Position);

            ImGui.PopID();
        }

        ImGui.EndTable();
    }

    private ISharedImmediateTexture? GetMarkerIcon(uint iconId)
    {
        if (iconId == 0)
            return null;

        if (markerIconCache.TryGetValue(iconId, out var cached))
            return cached;

        if (!Svc.Texture.TryGetFromGameIcon(new GameIconLookup(iconId), out var texture))
        {
            markerIconCache[iconId] = null;
            return null;
        }

        markerIconCache[iconId] = texture;
        return texture;
    }

    private void DrawCommandsPage()
    {
        DrawSectionTitle("命令说明");
        ImGui.TextDisabled("点击命令即可复制到剪贴板。");
        ImGui.SetNextItemWidth(300f);
        ImGui.InputText("筛选##CommandFilter", ref commandFilter, 128);

        var tableFlags = ImGuiTableFlags.RowBg |
                         ImGuiTableFlags.BordersInnerH |
                         ImGuiTableFlags.SizingStretchProp |
                         ImGuiTableFlags.ScrollY;
        if (!ImGui.BeginTable(
                "QuickTeleportCommandHelp",
                2,
                tableFlags,
                new Vector2(0f, ImGui.GetContentRegionAvail().Y)))
            return;

        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn("命令", ImGuiTableColumnFlags.WidthFixed, 150f);
        ImGui.TableSetupColumn("说明", ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableHeadersRow();

        foreach (var (command, helpMessage) in plugin.CommandsDictionary)
        {
            if (!string.IsNullOrWhiteSpace(commandFilter) &&
                !command.Contains(commandFilter, StringComparison.OrdinalIgnoreCase) &&
                !helpMessage.Contains(commandFilter, StringComparison.OrdinalIgnoreCase))
                continue;

            ImGui.PushID(command);
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            if (ImGui.Button(command, new Vector2(-1f, 0f)))
                ImGui.SetClipboardText(command);

            ImGui.TableNextColumn();
            ImGui.TextWrapped(helpMessage);
            ImGui.PopID();
        }

        ImGui.EndTable();
    }

    private bool MarkerMatchesFilter(QuickTeleportMarker marker)
    {
        if (string.IsNullOrWhiteSpace(markerFilter))
            return true;

        return marker.Name.Contains(markerFilter, StringComparison.OrdinalIgnoreCase) ||
               marker.Source.Contains(markerFilter, StringComparison.OrdinalIgnoreCase) ||
               marker.ExtraInfo.Contains(markerFilter, StringComparison.OrdinalIgnoreCase) ||
               marker.IconId.ToString().Contains(markerFilter, StringComparison.OrdinalIgnoreCase);
    }

    private void DrawTargetRow(string name, Vector3 position, string description, string id)
    {
        ImGui.PushID(id);
        if (ImGui.BeginTable("TargetRow", 3, ImGuiTableFlags.SizingStretchProp))
        {
            ImGui.TableSetupColumn("Name", ImGuiTableColumnFlags.WidthStretch, 1f);
            ImGui.TableSetupColumn("Position", ImGuiTableColumnFlags.WidthStretch, 1f);
            ImGui.TableSetupColumn("Action", ImGuiTableColumnFlags.WidthFixed, 80f);
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(name);
            ImGui.TextDisabled(description);
            ImGui.TableNextColumn();
            ImGui.TextUnformatted($"{position.X:F2}, {position.Y:F2}, {position.Z:F2}");
            ImGui.TableNextColumn();
            if (ImGui.Button("传送", new Vector2(-1f, 0f)))
                TeleportTo(position);
            ImGui.EndTable();
        }

        ImGui.PopID();
        ImGui.Separator();
    }

    private static void DrawSectionTitle(string title)
    {
        ImGui.TextColored(ImGuiColors.TankBlue, title);
        ImGui.Separator();
        ImGui.Spacing();
    }

    private void TeleportTo(
        Vector3 position,
        bool rememberCurrentPosition = true,
        bool useDivePacket = false)
    {
        var player = StaticUtils.LocalPlayer;
        if (player is null)
            return;

        if (rememberCurrentPosition)
        {
            lastPosition = player.Position;
            hasLastPosition = true;
        }

        if (useDivePacket)
            StaticUtils.TeleportMeByDivePacket(position);
        else
            StaticUtils.TeleportSmartInZone(position);
    }

    internal void TeleportToFlagCommand() => TeleportToFlag(useDivePacketWhenFar: true);

    internal void TeleportToMouseCommand() => TeleportToMouse();

    internal void TeleportToTargetCommand() => TeleportToTarget();

    internal void TeleportToWaymarkCommand(string waymark) => TeleportToWaymark(waymark);

    internal void TeleportToGroundCommand() => TeleportToGround();

    internal void TeleportBackCommand()
    {
        if (!hasLastPosition)
        {
            Svc.Chat.PrintError("快捷传送面板还没有记录上一个位置。");
            return;
        }

        TeleportTo(lastPosition, rememberCurrentPosition: false);
    }

    internal void TeleportByOffsetCommand(string args)
    {
        var split = args.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (split.Length != 2 || !TryParseCommandFloat(split[1], out var distance) || !float.IsFinite(distance))
        {
            Svc.Chat.PrintError("格式：/tpoffset <x|y|z> <距离>。");
            return;
        }

        Vector3? direction = split[0].ToUpperInvariant() switch
        {
            "X" => Vector3.UnitX,
            "Y" => Vector3.UnitY,
            "Z" => Vector3.UnitZ,
            _ => null
        };
        if (!direction.HasValue)
        {
            Svc.Chat.PrintError("偏移轴只支持 X、Y 或 Z。");
            return;
        }

        var player = StaticUtils.LocalPlayer;
        if (player is not null)
            TeleportTo(player.Position + direction.Value * distance);
    }

    internal void TeleportToSavedPointCommand(string args)
    {
        if (string.IsNullOrWhiteSpace(args))
        {
            Svc.Chat.PrintError("格式：/tppoint <序号|名称>。");
            return;
        }

        var list = GetCurrentList();
        if (list is null || list.TPs.Count == 0)
        {
            Svc.Chat.PrintError("当前地图没有可用的传送列表。");
            return;
        }

        var query = args.Trim();
        var point = ResolveByIndexOrName(list.TPs, query, static item => item.Name);
        if (point is null)
        {
            Svc.Chat.PrintError($"没有找到传送点：{query}");
            return;
        }

        TeleportTo(point.GetPos());
    }

    internal void TeleportToMarkerCommand(string args, bool quests)
    {
        if (string.IsNullOrWhiteSpace(args))
        {
            Svc.Chat.PrintError(quests
                ? "格式：/tpquest <序号|名称>。"
                : "格式：/tpmarker <序号|名称>。");
            return;
        }

        markerScanner.RefreshIfNeeded(true);
        var markers = quests ? markerScanner.QuestMarkers : markerScanner.MapMarkers;
        var query = args.Trim();
        if (quests && query == "0")
        {
            StartNearestQuestTeleport();
            return;
        }

        var marker = ResolveMarker(markers, query);
        if (marker is null)
        {
            Svc.Chat.PrintError($"没有找到{(quests ? "任务目标" : "地图标记")}：{query}");
            return;
        }

        if (quests)
            StartQuestTeleport(marker);
        else
            TeleportTo(marker.Position);
    }

    internal void CancelPendingOperation()
    {
        if (markerScanner.CancelPendingInteraction())
            Svc.Chat.Print("已取消任务传送与交互流程。");
        else
            Svc.Chat.Print("当前没有正在执行的任务传送流程。");
    }

    private void StartQuestTeleport(QuickTeleportMarker marker)
    {
        var player = StaticUtils.LocalPlayer;
        if (player is null)
            return;

        var origin = player.Position;
        if (!markerScanner.StartQuestTeleport(marker))
            return;

        lastPosition = origin;
        hasLastPosition = true;
    }

    private void StartNearestQuestTeleport()
    {
        var player = StaticUtils.LocalPlayer;
        if (player is null)
            return;

        var origin = player.Position;
        if (!markerScanner.StartNearestQuestTeleport())
            return;

        lastPosition = origin;
        hasLastPosition = true;
    }

    private void TeleportToMouse()
    {
        if (TryGetMousePosition(out var position))
            TeleportTo(position);
        else
            Svc.Chat.PrintError("鼠标当前没有指向可用的世界位置。");
    }

    private void TeleportToTarget()
    {
        var target = StaticUtils.CurrentTarget;
        if (target is null)
        {
            Svc.Chat.PrintError("请先选择目标。");
            return;
        }

        TeleportTo(target.Position);
    }

    private void TeleportToFlag(bool useDivePacketWhenFar = false)
    {
        if (TryGetFlagPosition(out var position))
        {
            var player = StaticUtils.LocalPlayer;
            var useDivePacket = useDivePacketWhenFar &&
                                player is not null &&
                                Vector3.DistanceSquared(player.Position, position) >
                                FlagCommandDiveTpDistance * FlagCommandDiveTpDistance;
            TeleportTo(position, useDivePacket: useDivePacket);
        }
        else
            Svc.Chat.PrintError("当前地图没有可用旗标。");
    }

    private void TeleportToGround()
    {
        var player = StaticUtils.LocalPlayer;
        if (player is null || !StaticUtils.TryGetNearestVerticalCollision(player.Position, out var position))
        {
            Svc.Chat.PrintError("当前位置没有检测到可用的地面碰撞。");
            return;
        }

        TeleportTo(position);
    }

    private void TeleportToWaymark(string waymark)
    {
        var position = Vector3.Zero;
        if (!StaticUtils.TryGetWayMarkPos(waymark, ref position))
        {
            Svc.Chat.PrintError("场地标点不存在，支持 A/B/C/D/1/2/3/4。");
            return;
        }

        TeleportTo(position);
    }

    private void AddMousePoint()
    {
        if (!TryGetMousePosition(out var position))
        {
            Svc.Chat.PrintError("鼠标当前没有指向可用的世界位置。");
            return;
        }

        AddPoint("鼠标位置", position);
    }

    private void AddPoint(string name, Vector3 position)
    {
        EnsureCurrentList().TPs.Add(new TP(name, position));
        config.Save();
    }

    private void MarkConfigDirty()
    {
        pendingConfigSave = true;
        pendingConfigSaveAt = Environment.TickCount64;
    }

    private void FlushPendingConfigSave(bool force = false)
    {
        if (!pendingConfigSave)
            return;

        if (!force && Environment.TickCount64 - pendingConfigSaveAt < 500)
            return;

        config.Save();
        pendingConfigSave = false;
    }

    private TPList EnsureCurrentList()
    {
        var current = GetCurrentList();
        if (current is not null)
            return current;

        current = new TPList(Svc.ClientState.TerritoryType);
        config.TPLists.Add(current);
        config.Save();
        return current;
    }

    private TPList? GetCurrentList()
    {
        var territoryId = Svc.ClientState.TerritoryType;
        var current = config.TPLists?.FirstOrDefault(x => x is not null && x.MapId == territoryId);
        if (current is not null)
            current.TPs ??= new List<TP>();
        return current;
    }

    private void ImportAnyList()
    {
        var text = ImGui.GetClipboardText();
        if (string.IsNullOrWhiteSpace(text))
        {
            Svc.Chat.PrintError("剪贴板中没有可导入的传送列表。");
            return;
        }

        try
        {
            var imported = TPList.FromJson(text);
            if (imported is null || imported.MapId == 0)
            {
                Svc.Chat.PrintError("剪贴板中的传送列表格式无效。");
                return;
            }

            imported.TPs = (imported.TPs ?? new List<TP>())
                .Where(point => point is not null)
                .ToList();
            if (string.IsNullOrWhiteSpace(imported.MapName))
                imported.MapName = GetTerritoryName(imported.MapId);

            var current = config.TPLists.FirstOrDefault(list => list.MapId == imported.MapId);
            var addedCount = 0;
            if (current is null)
            {
                config.TPLists.Add(imported);
                addedCount = imported.TPs.Count;
            }
            else
            {
                current.TPs ??= new List<TP>();
                foreach (var point in imported.TPs)
                {
                    if (current.TPs.Any(existing =>
                            existing.Name == point.Name && existing.GetPos() == point.GetPos()))
                        continue;

                    current.TPs.Add(point);
                    addedCount++;
                }
            }

            config.Save();
            Svc.Chat.Print($"已导入地图 #{imported.MapId}，新增 {addedCount} 个传送点。");
        }
        catch (Exception exception)
        {
            Svc.Chat.PrintError($"导入传送列表失败：{exception.Message}");
        }
    }

    private void ImportCurrentList()
    {
        var text = ImGui.GetClipboardText();
        if (string.IsNullOrWhiteSpace(text))
            return;

        try
        {
            var imported = TPList.FromJson(text);
            if (imported is null || imported.MapId != Svc.ClientState.TerritoryType)
            {
                Svc.Chat.PrintError("剪切板中的列表不属于当前地图。");
                return;
            }

            imported.TPs = (imported.TPs ?? new List<TP>())
                .Where(point => point is not null)
                .ToList();
            var current = EnsureCurrentList();
            current.TPs ??= new List<TP>();
            foreach (var point in imported.TPs)
            {
                if (!current.TPs.Any(x => x.Name == point.Name && x.GetPos() == point.GetPos()))
                    current.TPs.Add(point);
            }

            config.Save();
        }
        catch (Exception exception)
        {
            Svc.Chat.PrintError($"导入传送列表失败：{exception.Message}");
        }
    }

    private static bool TryGetMousePosition(out Vector3 position)
    {
        return Svc.GameGui.ScreenToWorld(ImGui.GetMousePos(), out position, 100000f);
    }

    private static unsafe bool TryGetFlagPosition(out Vector3 position)
    {
        position = Vector3.Zero;
        var player = StaticUtils.LocalPlayer;
        var agentMap = AgentMap.Instance();
        if (player is null || agentMap is null || agentMap->FlagMarkerCount == 0)
            return false;

        var marker = agentMap->FlagMapMarkers[0];
        if (marker.TerritoryId != Svc.ClientState.TerritoryType)
            return false;

        position = new Vector3(marker.XFloat, player.Position.Y, marker.YFloat);
        return true;
    }

    private static string GetTerritoryName(uint territoryId)
    {
        try
        {
            return Svc.Data.GetExcelSheet<TerritoryType>().GetRow(territoryId).PlaceName.Value.Name.ToString();
        }
        catch
        {
            return "未知地图";
        }
    }

    private static T ResolveByIndexOrName<T>(IReadOnlyList<T> items, string query, Func<T, string> getName)
        where T : class
    {
        if (int.TryParse(query, out var index))
            return index >= 1 && index <= items.Count ? items[index - 1] : null;

        return items.FirstOrDefault(item => getName(item).Equals(query, StringComparison.OrdinalIgnoreCase)) ??
               items.FirstOrDefault(item => getName(item).Contains(query, StringComparison.OrdinalIgnoreCase));
    }

    private static QuickTeleportMarker ResolveMarker(IReadOnlyList<QuickTeleportMarker> markers, string query)
    {
        if (int.TryParse(query, out var index))
            return index >= 1 && index <= markers.Count ? markers[index - 1] : null;

        var playerPosition = StaticUtils.LocalPlayer?.Position ?? Vector3.Zero;
        return markers
            .Where(marker => marker.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                             marker.Source.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                             marker.ExtraInfo.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                             marker.IconId.ToString().Contains(query, StringComparison.OrdinalIgnoreCase))
            .OrderBy(marker => Vector3.DistanceSquared(playerPosition, marker.Position))
            .FirstOrDefault();
    }

    private static bool TryParseCommandFloat(string value, out float result) =>
        float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out result) ||
        float.TryParse(value, out result);

}
