#nullable enable

using System;
using System.Numerics;
using Dalamud.Plugin.Ipc.Exceptions;
using ECommons.DalamudServices;
using ECommons.Logging;

namespace Teleport;

internal static class QuickTeleportIpc
{
    private const string NavReady = "vnavmesh.Nav.IsReady";
    private const string SetTolerance = "vnavmesh.Path.SetTolerance";
    private const string PathfindAndMoveTo = "vnavmesh.SimpleMove.PathfindAndMoveTo";
    private const string PathfindInProgress = "vnavmesh.SimpleMove.PathfindInProgress";
    private const string StopPath = "vnavmesh.Path.Stop";
    private const string UseEventItem = "DailyRoutines.Modules.AutoUseEventItem.UseEventItem";

    internal static bool IsVnavmeshAvailable()
    {
        try
        {
            return Svc.PluginInterface.GetIpcSubscriber<bool>(NavReady).HasFunction &&
                   Svc.PluginInterface.GetIpcSubscriber<float, object>(SetTolerance).HasAction &&
                   Svc.PluginInterface.GetIpcSubscriber<Vector3, bool, bool>(PathfindAndMoveTo).HasFunction &&
                   Svc.PluginInterface.GetIpcSubscriber<bool>(PathfindInProgress).HasFunction;
        }
        catch (IpcError)
        {
            return false;
        }
    }

    internal static bool IsVnavmeshReady()
    {
        try
        {
            var subscriber = Svc.PluginInterface.GetIpcSubscriber<bool>(NavReady);
            return subscriber.HasFunction && subscriber.InvokeFunc();
        }
        catch (IpcError)
        {
            return false;
        }
    }

    internal static bool IsPathfindInProgress()
    {
        try
        {
            var subscriber = Svc.PluginInterface.GetIpcSubscriber<bool>(PathfindInProgress);
            return subscriber.HasFunction && subscriber.InvokeFunc();
        }
        catch (IpcError)
        {
            return false;
        }
    }

    internal static bool TryPathfindAndMoveTo(Vector3 target, bool fly)
    {
        try
        {
            var tolerance = Svc.PluginInterface.GetIpcSubscriber<float, object>(SetTolerance);
            var pathfind = Svc.PluginInterface.GetIpcSubscriber<Vector3, bool, bool>(PathfindAndMoveTo);
            if (!tolerance.HasAction || !pathfind.HasFunction)
                return false;

            tolerance.InvokeAction(3f);
            return pathfind.InvokeFunc(target, fly);
        }
        catch (IpcError)
        {
            return false;
        }
        catch (Exception exception)
        {
            PluginLog.Warning($"调用 vnavmesh 寻路失败：{exception.Message}");
            return false;
        }
    }

    internal static void StopPathfind()
    {
        try
        {
            var subscriber = Svc.PluginInterface.GetIpcSubscriber<object>(StopPath);
            if (subscriber.HasAction)
                subscriber.InvokeAction();
        }
        catch (IpcError)
        {
            // vnavmesh is optional.
        }
        catch (Exception exception)
        {
            PluginLog.Debug($"停止 vnavmesh 寻路失败：{exception.Message}");
        }
    }

    internal static void TryUseEventItem()
    {
        try
        {
            var subscriber = Svc.PluginInterface.GetIpcSubscriber<object>(UseEventItem);
            if (subscriber.HasAction)
                subscriber.InvokeAction();
        }
        catch (IpcError)
        {
            // DailyRoutines' event-item helper is optional.
        }
        catch (Exception exception)
        {
            PluginLog.Debug($"调用任务事件物品失败：{exception.Message}");
        }
    }
}
