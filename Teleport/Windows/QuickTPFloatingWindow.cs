using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Windowing;
using ECommons.DalamudServices;
using ECommons.Logging;
using System;
using System.Numerics;

namespace Teleport.Windows;

public sealed class QuickTPFloatingWindow : Window
{
    private const float IconSize = 48f;
    private const string IconResourceName = "Teleport.PluginIcon.jpg";

    private readonly QuickTPWindow quickTPWindow;
    private readonly ISharedImmediateTexture iconTexture;

    private bool isDragging;
    private Vector2 dragOffset;
    private float currentAlpha = 0.55f;
    private bool textureLoadErrorLogged;

    public QuickTPFloatingWindow(QuickTPWindow quickTPWindow)
        : base(
            "###XTeleportQuickTeleportFloatingIcon",
            ImGuiWindowFlags.NoDecoration |
            ImGuiWindowFlags.AlwaysAutoResize |
            ImGuiWindowFlags.NoScrollbar |
            ImGuiWindowFlags.NoScrollWithMouse |
            ImGuiWindowFlags.NoMove |
            ImGuiWindowFlags.NoDocking |
            ImGuiWindowFlags.NoBringToFrontOnFocus |
            ImGuiWindowFlags.NoFocusOnAppearing |
            ImGuiWindowFlags.NoNav)
    {
        this.quickTPWindow = quickTPWindow;
        iconTexture = Svc.Texture.GetFromManifestResource(
            typeof(QuickTPFloatingWindow).Assembly,
            IconResourceName);

        IsOpen = true;
        RespectCloseHotkey = false;
        ShowCloseButton = false;
        InhibitAtkCollision = true;
    }

    public override void PreDraw()
    {
        var viewport = ImGui.GetMainViewport();
        var initialPosition = viewport.WorkPos + new Vector2(24f, Math.Min(220f, viewport.WorkSize.Y * 0.25f));
        ImGui.SetNextWindowPos(initialPosition, ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowBgAlpha(0f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 4f);
    }

    public override void PostDraw()
    {
        ImGui.PopStyleVar(3);
    }

    public override void Draw()
    {
        var iconSize = new Vector2(IconSize);
        KeepWindowOnScreen(iconSize);

        if (iconTexture.TryGetWrap(out var texture, out var loadException) && texture is not null)
        {
            ImGui.Image(
                texture.Handle,
                iconSize,
                Vector2.Zero,
                Vector2.One,
                new Vector4(1f, 1f, 1f, currentAlpha));
        }
        else
        {
            if (loadException is not null && !textureLoadErrorLogged)
            {
                textureLoadErrorLogged = true;
                PluginLog.Warning($"加载悬浮图标失败：{loadException}");
            }

            ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.12f, 0.12f, 0.12f, currentAlpha));
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(0.2f, 0.2f, 0.2f, 1f));
            ImGui.Button("TP##XTeleportFloatingIconFallback", iconSize);
            ImGui.PopStyleColor(2);
        }

        var hovered = ImGui.IsItemHovered();
        var targetAlpha = hovered || isDragging ? 1f : 0.55f;
        var transition = Math.Min(ImGui.GetIO().DeltaTime * 10f, 1f);
        currentAlpha += (targetAlpha - currentAlpha) * transition;

        if (hovered)
        {
            ImGui.SetTooltip("打开或关闭快捷传送面板\n按住右键拖动图标");

            if (ImGui.IsMouseClicked(ImGuiMouseButton.Left))
                quickTPWindow.TogglePanel();

            if (ImGui.IsMouseClicked(ImGuiMouseButton.Right))
            {
                isDragging = true;
                dragOffset = ImGui.GetMousePos() - ImGui.GetWindowPos();
            }
        }

        if (!isDragging)
            return;

        if (ImGui.IsMouseDown(ImGuiMouseButton.Right))
        {
            ImGui.SetWindowPos(ImGui.GetMousePos() - dragOffset, ImGuiCond.Always);
        }
        else
        {
            isDragging = false;
        }
    }

    private static void KeepWindowOnScreen(Vector2 windowSize)
    {
        var viewport = ImGui.GetMainViewport();
        var minimum = viewport.WorkPos;
        var maximum = viewport.WorkPos + Vector2.Max(viewport.WorkSize - windowSize, Vector2.Zero);
        var current = ImGui.GetWindowPos();
        var clamped = Vector2.Clamp(current, minimum, maximum);
        if (Vector2.DistanceSquared(current, clamped) > 0.01f)
            ImGui.SetWindowPos(clamped, ImGuiCond.Always);
    }
}
