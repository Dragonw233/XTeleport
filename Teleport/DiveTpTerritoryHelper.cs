using ECommons.DalamudServices;
using Lumina.Excel.Sheets;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Teleport;

internal static class DiveTpTerritoryHelper
{
    private static readonly HashSet<uint> DrCnTcIntendedUses =
        [1, 18, 31, 41, 47, 48, 52, 53, 61];
    private static bool initializedForSession;

    internal static void EnsureInitialized()
    {
        if (initializedForSession)
            return;

        var config = Plugin.Configuration;
        var currentDefaults = BuildDrDefaultTerritories();
        var changed = false;

        config.DiveTpTerritories ??= new HashSet<uint>();
        config.DiveTpDefaultTerritoriesSnapshot ??= new HashSet<uint>();

        if (!config.DiveTpTerritoriesInitialized)
        {
            config.DiveTpTerritories = currentDefaults.ToHashSet();
            config.DiveTpTerritoriesInitialized = true;
            changed = true;
        }
        else if (config.DiveTpDefaultTerritoriesSnapshot.Count == 0)
        {
            // Legacy configs stored only the expanded defaults. Add a single newly appended
            // territory when the saved set is otherwise still exactly the old default set.
            var missingDefaults = currentDefaults.Except(config.DiveTpTerritories).ToArray();
            var hasCustomTerritories = config.DiveTpTerritories.Except(currentDefaults).Any();
            var savedMaximum = config.DiveTpTerritories.Count == 0
                ? 0u
                : config.DiveTpTerritories.Max();
            if (!hasCustomTerritories &&
                missingDefaults.Length == 1 &&
                missingDefaults[0] > savedMaximum)
            {
                changed |= config.DiveTpTerritories.Add(missingDefaults[0]);
            }
        }
        else if (!config.DiveTpDefaultTerritoriesSnapshot.SetEquals(currentDefaults))
        {
            var userRemoved = config.DiveTpDefaultTerritoriesSnapshot
                                    .Except(config.DiveTpTerritories)
                                    .ToHashSet();
            var userAdded = config.DiveTpTerritories
                                  .Except(config.DiveTpDefaultTerritoriesSnapshot)
                                  .ToHashSet();
            var synchronizedTerritories = currentDefaults
                                           .Except(userRemoved)
                                           .Concat(userAdded)
                                           .ToHashSet();

            if (!config.DiveTpTerritories.SetEquals(synchronizedTerritories))
            {
                config.DiveTpTerritories = synchronizedTerritories;
                changed = true;
            }
        }

        if (!config.DiveTpDefaultTerritoriesSnapshot.SetEquals(currentDefaults))
        {
            config.DiveTpDefaultTerritoriesSnapshot = currentDefaults;
            changed = true;
        }

        initializedForSession = true;
        if (changed)
            config.Save();
    }

    internal static HashSet<uint> BuildDrDefaultTerritories()
    {
        return Svc.Data.GetExcelSheet<TerritoryType>()
                  .Where(x => DrCnTcIntendedUses.Contains(x.TerritoryIntendedUse.RowId))
                  .Select(x => x.RowId)
                  .ToHashSet();
    }

    internal static void ResetToDrDefaults()
    {
        var currentDefaults = BuildDrDefaultTerritories();
        Plugin.Configuration.DiveTpTerritories = currentDefaults.ToHashSet();
        Plugin.Configuration.DiveTpDefaultTerritoriesSnapshot = currentDefaults;
        Plugin.Configuration.DiveTpTerritoriesInitialized = true;
        Plugin.Configuration.Save();
    }

    internal static void ReplaceTerritories(IEnumerable<uint> territories)
    {
        Plugin.Configuration.DiveTpTerritories = territories.Where(x => x != 0).ToHashSet();
        Plugin.Configuration.DiveTpTerritoriesInitialized = true;
        Plugin.Configuration.Save();
    }

    internal static bool ShouldUseDivePacket(Vector3 origin, Vector3 target)
    {
        EnsureInitialized();

        var territoryId = Svc.ClientState.TerritoryType;
        if (!Plugin.Configuration.DiveTpTerritories.Contains(territoryId))
            return false;

        if (IsOnlyYAxisChanged(origin, target))
            return false;

        var distanceSquared = Vector3.DistanceSquared(origin, target);
        if (distanceSquared < 8f)
            return false;

        try
        {
            var intendedUse = Svc.Data.GetExcelSheet<TerritoryType>()
                                 .GetRow(territoryId)
                                 .TerritoryIntendedUse.RowId;
            if (intendedUse == 61 && distanceSquared < 9216f)
                return false;
        }
        catch
        {
            return false;
        }

        return true;
    }

    private static bool IsOnlyYAxisChanged(
        Vector3 origin,
        Vector3 target,
        float xzTolerance = 2f,
        float yTolerance = 0.0001f)
    {
        return Math.Abs(origin.X - target.X) < xzTolerance &&
               Math.Abs(origin.Z - target.Z) < xzTolerance &&
               Math.Abs(origin.Y - target.Y) >= yTolerance;
    }
}
