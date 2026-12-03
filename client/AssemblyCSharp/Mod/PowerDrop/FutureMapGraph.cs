#nullable disable
using System;
using System.Collections.Generic;

namespace AutoGiamSM.ClientMod
{
    public enum MapStepKind
    {
        Waypoint = 0,
        NpcMenu = 1,
        CalickMenu = 2,
        Capsule = 3,
        SpecialMove = 4
    }

    public sealed class MapEdge
    {
        public int FromMap;
        public int ToMap;
        public MapStepKind Kind;
        public int NpcId;
        public int MenuIndex;
        public string PortalCaption = string.Empty;
        public int TargetX;
        public int TargetY;
    }

    public sealed class CapsuleDestination
    {
        public int Index;
        public int MapId;
        public string RawName = string.Empty;
    }

    public sealed class MapPathResult
    {
        public bool Found;
        public List<MapEdge> Steps = new List<MapEdge>();
        public bool UsedCapsule;
        public int CapsuleIndex = -1;
        public int CapsuleMapId = -1;
    }

    public static class FutureMapGraph
    {
        public const int ItemCapsuleNormal = 193;
        public const int ItemCapsuleVip = 194;
        public const int CalickNpcId = 38;
        public const int CalickMenuIndex = 1;
        public const long CapsuleCooldownMs = 10500L;
        public const long CapsulePanelWaitMs = 3000L;

        private static readonly int[] FutureMapIds = new int[] { 102, 92, 93, 94, 96, 97, 98, 99, 100, 103 };
        private static readonly int[] CalickMapIds = new int[] { 27, 28, 29 };
        private static readonly int[] HomeMapIds = new int[] { 21, 22, 23 };

        public static bool IsFutureMap(int mapId)
        {
            for (int i = 0; i < FutureMapIds.Length; i++)
            {
                if (FutureMapIds[i] == mapId) return true;
            }
            return false;
        }

        public static bool IsCalickMap(int mapId)
        {
            for (int i = 0; i < CalickMapIds.Length; i++)
            {
                if (CalickMapIds[i] == mapId) return true;
            }
            return false;
        }

        public static bool IsHomeMap(int mapId)
        {
            for (int i = 0; i < HomeMapIds.Length; i++)
            {
                if (HomeMapIds[i] == mapId) return true;
            }
            return false;
        }

        public static bool IsKnownMap(int mapId)
        {
            return mapId >= 0 && (IsHomeMap(mapId) || mapId == 40 || mapId == 41 || BuildGraph(0, null).ContainsKey(mapId));
        }

        public static int GetHomeMapId(int cgender)
        {
            int g = ClampGender(cgender);
            return 21 + g;
        }

        public static int GetSpaceStationMapId(int cgender)
        {
            int g = ClampGender(cgender);
            return 24 + g;
        }

        public static bool IsOfflinePortal(int fromMap, int toMap, bool wpIsOffline)
        {
            if (wpIsOffline) return true;
            if ((fromMap == 39 && toMap == 21) || (fromMap == 21 && toMap == 39)) return true;
            if ((fromMap == 40 && toMap == 22) || (fromMap == 22 && toMap == 40)) return true;
            if ((fromMap == 41 && toMap == 23) || (fromMap == 23 && toMap == 41)) return true;
            if ((fromMap == 21 && toMap == 0) || (fromMap == 0 && toMap == 21)) return true;
            if ((fromMap == 22 && toMap == 7) || (fromMap == 7 && toMap == 22)) return true;
            if ((fromMap == 23 && toMap == 14) || (fromMap == 14 && toMap == 23)) return true;
            return false;
        }

        public static int PreferCapsuleItem(bool hasVip194, bool hasNormal193)
        {
            if (hasVip194) return ItemCapsuleVip;
            if (hasNormal193) return ItemCapsuleNormal;
            return 0;
        }

        public static string GetSpaceStationCaption(int destMapId)
        {
            if (destMapId == 24) return "Trái Đất";
            if (destMapId == 25) return "Namếc";
            if (destMapId == 26) return "Xayda";
            if (destMapId == 84) return "Siêu thị";
            return string.Empty;
        }

        public static List<CapsuleDestination> ResolveCapsuleEntries(
            string[] capsuleMapNames,
            int cgender,
            string[] allGameMapNames,
            int lastCapsuleReturnMapId)
        {
            List<CapsuleDestination> result = new List<CapsuleDestination>();
            if (capsuleMapNames == null || capsuleMapNames.Length == 0)
            {
                return result;
            }

            for (int i = 0; i < capsuleMapNames.Length; i++)
            {
                string raw = capsuleMapNames[i];
                if (IsBlank(raw)) continue;

                int resolved = ResolveSingleCapsuleMapId(raw.Trim(), cgender, allGameMapNames, lastCapsuleReturnMapId);
                if (resolved >= 0)
                {
                    result.Add(new CapsuleDestination
                    {
                        Index = i,
                        MapId = resolved,
                        RawName = raw.Trim()
                    });
                }
            }
            return result;
        }

        public static bool ShouldSkipCapsuleForShortWalk(int startMap, MapPathResult walkPath)
        {
            if (IsFutureMap(startMap)) return false;
            return walkPath != null && walkPath.Found && walkPath.Steps.Count <= 3;
        }

        public static MapPathResult FindShortestPath(
            int startMap,
            int targetMap,
            int cgender,
            ICollection<int> maskedCalickMaps)
        {
            MapPathResult res = new MapPathResult();
            if (startMap == targetMap)
            {
                res.Found = true;
                return res;
            }

            Dictionary<int, List<MapEdge>> adj = BuildGraph(cgender, maskedCalickMaps);
            Queue<int> queue = new Queue<int>();
            Dictionary<int, MapEdge> parentEdge = new Dictionary<int, MapEdge>();
            Dictionary<int, bool> visited = new Dictionary<int, bool>();

            visited[startMap] = true;
            queue.Enqueue(startMap);

            bool found = false;
            while (queue.Count > 0)
            {
                int cur = queue.Dequeue();
                if (cur == targetMap)
                {
                    found = true;
                    break;
                }

                List<MapEdge> edges;
                if (!adj.TryGetValue(cur, out edges)) continue;

                for (int i = 0; i < edges.Count; i++)
                {
                    MapEdge e = edges[i];
                    if (visited.ContainsKey(e.ToMap)) continue;
                    visited[e.ToMap] = true;
                    parentEdge[e.ToMap] = e;
                    queue.Enqueue(e.ToMap);
                }
            }

            if (!found)
            {
                return res;
            }

            List<MapEdge> reversed = new List<MapEdge>();
            int trace = targetMap;
            while (trace != startMap)
            {
                MapEdge step = parentEdge[trace];
                reversed.Add(step);
                trace = step.FromMap;
            }
            for (int i = reversed.Count - 1; i >= 0; i--)
            {
                res.Steps.Add(reversed[i]);
            }
            res.Found = true;
            return res;
        }

        public static MapPathResult FindBestPath(
            int startMap,
            int targetMap,
            int cgender,
            ICollection<int> maskedCalickMaps,
            string[] capsuleMapNames,
            string[] allGameMapNames,
            int lastCapsuleReturnMapId,
            bool useCapsule,
            bool capsuleReady)
        {
            MapPathResult walk = FindShortestPath(startMap, targetMap, cgender, maskedCalickMaps);
            if (!useCapsule || !capsuleReady || capsuleMapNames == null || capsuleMapNames.Length == 0)
            {
                return walk;
            }

            if (ShouldSkipCapsuleForShortWalk(startMap, walk))
            {
                return walk;
            }

            List<CapsuleDestination> caps = ResolveCapsuleEntries(
                capsuleMapNames, cgender, allGameMapNames, lastCapsuleReturnMapId);

            MapPathResult best = walk;
            int bestCost = walk.Found ? walk.Steps.Count : int.MaxValue;

            for (int i = 0; i < caps.Count; i++)
            {
                CapsuleDestination cap = caps[i];
                if (cap.MapId == startMap) continue;

                MapPathResult tail = FindShortestPath(cap.MapId, targetMap, cgender, maskedCalickMaps);
                if (!tail.Found) continue;

                int totalCost = 1 + tail.Steps.Count;
                if (totalCost < bestCost)
                {
                    bestCost = totalCost;
                    MapPathResult candidate = new MapPathResult
                    {
                        Found = true,
                        UsedCapsule = true,
                        CapsuleIndex = cap.Index,
                        CapsuleMapId = cap.MapId
                    };
                    candidate.Steps.Add(new MapEdge
                    {
                        FromMap = startMap,
                        ToMap = cap.MapId,
                        Kind = MapStepKind.Capsule,
                        MenuIndex = cap.Index,
                        PortalCaption = cap.RawName
                    });
                    for (int k = 0; k < tail.Steps.Count; k++)
                    {
                        candidate.Steps.Add(tail.Steps[k]);
                    }
                    best = candidate;
                }
            }

            return best;
        }

        private static int ResolveSingleCapsuleMapId(
            string entry,
            int cgender,
            string[] allGameMapNames,
            int lastCapsuleReturnMapId)
        {
            if (string.Equals(entry, "Về nhà", StringComparison.OrdinalIgnoreCase))
            {
                return GetHomeMapId(cgender);
            }
            if (string.Equals(entry, "Trạm tàu vũ trụ", StringComparison.OrdinalIgnoreCase))
            {
                return GetSpaceStationMapId(cgender);
            }
            if (entry.StartsWith("Về chỗ cũ:", StringComparison.OrdinalIgnoreCase))
            {
                string targetName = entry.Substring("Về chỗ cũ:".Length).Trim();
                if (allGameMapNames != null &&
                    lastCapsuleReturnMapId >= 0 &&
                    lastCapsuleReturnMapId < allGameMapNames.Length)
                {
                    string prevMapName = (allGameMapNames[lastCapsuleReturnMapId] ?? string.Empty).Trim();
                    if (string.Equals(prevMapName, targetName, StringComparison.OrdinalIgnoreCase))
                    {
                        return lastCapsuleReturnMapId;
                    }
                }
                return -1;
            }

            if (allGameMapNames != null)
            {
                for (int i = 0; i < allGameMapNames.Length; i++)
                {
                    if (!IsBlank(allGameMapNames[i]) &&
                        string.Equals(allGameMapNames[i].Trim(), entry, StringComparison.OrdinalIgnoreCase))
                    {
                        return i;
                    }
                }
            }
            return -1;
        }

        private static Dictionary<int, List<MapEdge>> BuildGraph(int cgender, ICollection<int> maskedCalickMaps)
        {
            return MapGraphEdges.BuildGraph(cgender, maskedCalickMaps, CalickMapIds);
        }

        private static int ClampGender(int cgender)
        {
            if (cgender < 0) return 0;
            if (cgender > 2) return 2;
            return cgender;
        }

        private static bool IsBlank(string s)
        {
            return s == null || s.Trim().Length == 0;
        }
    }
}
