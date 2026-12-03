#nullable disable
using System.Collections.Generic;

namespace AutoGiamSM.ClientMod
{
    public static class MapGraphEdges
    {
        public static Dictionary<int, List<MapEdge>> BuildGraph(
            int cgender,
            ICollection<int> maskedCalickMaps,
            int[] calickMapIds)
        {
            Dictionary<int, List<MapEdge>> adj = new Dictionary<int, List<MapEdge>>();

            int g = ClampGender(cgender);
            if (g == 0)
            {
                AddWaypoint(adj, 39, 21);
                AddBidirectionalWaypoint(adj, 21, 0);
            }
            else if (g == 1)
            {
                AddWaypoint(adj, 40, 22);
                AddBidirectionalWaypoint(adj, 22, 7);
            }
            else
            {
                AddWaypoint(adj, 41, 23);
                AddBidirectionalWaypoint(adj, 23, 14);
            }

            // Earth chains
            AddChain(adj, new int[] { 42, 0, 1, 2, 3, 4, 5, 6 });
            AddChain(adj, new int[] { 3, 27, 28, 29, 30 });
            AddBidirectionalWaypoint(adj, 2, 24);
            AddBidirectionalWaypoint(adj, 5, 29);
            AddBidirectionalWaypoint(adj, 1, 47);
            AddBidirectionalWaypoint(adj, 47, 111);
            AddSpecialOrWaypoint(adj, 47, 46, 100, 576);
            AddSpecialOrWaypoint(adj, 46, 47, 570, 576);
            AddSpecialOrWaypoint(adj, 46, 45, 100, 576);
            AddSpecialOrWaypoint(adj, 45, 46, 570, 576);

            // Namek chains
            AddChain(adj, new int[] { 43, 7, 8, 9, 11, 12, 13, 10 });
            AddChain(adj, new int[] { 11, 31, 32, 33, 34 });
            AddBidirectionalWaypoint(adj, 9, 25);
            AddBidirectionalWaypoint(adj, 13, 33);

            // Saiyan chains
            AddChain(adj, new int[] { 52, 44, 14, 15, 16, 17, 18, 20, 19 });
            AddChain(adj, new int[] { 17, 35, 36, 37, 38 });
            AddBidirectionalWaypoint(adj, 16, 26);
            AddBidirectionalWaypoint(adj, 20, 37);

            // Space Stations via NPC 10 / 11 / 12
            AddNpcEdge(adj, 24, 25, 10, 0, "Namếc");
            AddNpcEdge(adj, 24, 26, 10, 1, "Xayda");
            AddNpcEdge(adj, 24, 84, 10, 2, "Siêu thị");

            AddNpcEdge(adj, 25, 24, 11, 0, "Trái Đất");
            AddNpcEdge(adj, 25, 26, 11, 1, "Xayda");
            AddNpcEdge(adj, 25, 84, 11, 2, "Siêu thị");

            AddNpcEdge(adj, 26, 24, 12, 0, "Trái Đất");
            AddNpcEdge(adj, 26, 25, 12, 1, "Namếc");
            AddNpcEdge(adj, 26, 84, 12, 2, "Siêu thị");

            int homeStation = FutureMapGraph.GetSpaceStationMapId(g);
            AddNpcEdge(adj, 84, homeStation, 10, 0, FutureMapGraph.GetSpaceStationCaption(homeStation));

            // Nappa (19 <-> 68 via NPC 12, chain 68..80)
            AddNpcEdge(adj, 19, 68, 12, 1, "Nappa");
            AddNpcEdge(adj, 68, 19, 12, 0, "Xayda");
            AddChain(adj, new int[] { 68, 69, 70, 71, 72, 64, 65, 63, 66, 67, 73, 74, 75, 76, 77, 81, 82, 83, 79, 80 });

            // Cold (19 -> 109 via NPC 12 menu 0, 80 <-> 105, and Cold interior)
            AddNpcEdge(adj, 19, 109, 12, 0, "Cold");
            AddBidirectionalWaypoint(adj, 80, 105);
            AddChain(adj, new int[] { 109, 108, 107, 110, 106 });
            AddBidirectionalWaypoint(adj, 109, 105);
            AddBidirectionalWaypoint(adj, 109, 106);
            AddBidirectionalWaypoint(adj, 106, 107);
            AddBidirectionalWaypoint(adj, 108, 105);

            // Yardrat (80 <-> 131 via NPC 60)
            AddNpcEdge(adj, 80, 131, 60, 0, "Yardrat");
            AddNpcEdge(adj, 131, 80, 60, 1, "Nappa");
            AddChain(adj, new int[] { 131, 132, 133 });

            // Potaufeu (24 <-> 139 via NPC 63) & Santa (19 <-> 126 via NPC 53)
            AddNpcEdge(adj, 24, 139, 63, 0, "Potaufeu");
            AddNpcEdge(adj, 139, 24, 63, 0, "Trái Đất");
            AddNpcEdge(adj, 139, 25, 63, 1, "Namếc");
            AddNpcEdge(adj, 139, 26, 63, 2, "Xayda");
            AddBidirectionalWaypoint(adj, 139, 140);
            AddNpcEdge(adj, 19, 126, 53, 0, "Santa");
            AddNpcEdge(adj, 126, 19, 53, 0, "Vegeta");

            // Calick rotation ({27, 28, 29} -> 102 and 102 -> 24)
            if (calickMapIds != null)
            {
                for (int i = 0; i < calickMapIds.Length; i++)
                {
                    int mapId = calickMapIds[i];
                    if (maskedCalickMaps != null && maskedCalickMaps.Contains(mapId)) continue;
                    AddEdge(adj, new MapEdge
                    {
                        FromMap = mapId,
                        ToMap = 102,
                        Kind = MapStepKind.CalickMenu,
                        NpcId = FutureMapGraph.CalickNpcId,
                        MenuIndex = FutureMapGraph.CalickMenuIndex,
                        PortalCaption = "Tương lai"
                    });
                }
            }
            AddEdge(adj, new MapEdge
            {
                FromMap = 102,
                ToMap = 24,
                Kind = MapStepKind.CalickMenu,
                NpcId = FutureMapGraph.CalickNpcId,
                MenuIndex = FutureMapGraph.CalickMenuIndex,
                PortalCaption = "Quá khứ"
            });

            // Future chain (explicitly excludes 95)
            AddChain(adj, new int[] { 102, 92, 93, 94, 96, 97, 98, 99, 100, 103 });

            return adj;
        }

        private static void AddChain(Dictionary<int, List<MapEdge>> adj, int[] maps)
        {
            for (int i = 0; i < maps.Length - 1; i++)
            {
                AddBidirectionalWaypoint(adj, maps[i], maps[i + 1]);
            }
        }

        private static void AddWaypoint(Dictionary<int, List<MapEdge>> adj, int from, int to)
        {
            AddEdge(adj, new MapEdge { FromMap = from, ToMap = to, Kind = MapStepKind.Waypoint });
        }

        private static void AddBidirectionalWaypoint(Dictionary<int, List<MapEdge>> adj, int a, int b)
        {
            AddEdge(adj, new MapEdge { FromMap = a, ToMap = b, Kind = MapStepKind.Waypoint });
            AddEdge(adj, new MapEdge { FromMap = b, ToMap = a, Kind = MapStepKind.Waypoint });
        }

        private static void AddSpecialOrWaypoint(Dictionary<int, List<MapEdge>> adj, int a, int b, int x, int y)
        {
            AddEdge(adj, new MapEdge
            {
                FromMap = a,
                ToMap = b,
                Kind = MapStepKind.SpecialMove,
                TargetX = x,
                TargetY = y
            });
        }

        private static void AddNpcEdge(Dictionary<int, List<MapEdge>> adj, int from, int to, int npcId, int menuIdx, string caption)
        {
            AddEdge(adj, new MapEdge
            {
                FromMap = from,
                ToMap = to,
                Kind = MapStepKind.NpcMenu,
                NpcId = npcId,
                MenuIndex = menuIdx,
                PortalCaption = caption
            });
        }

        private static void AddEdge(Dictionary<int, List<MapEdge>> adj, MapEdge edge)
        {
            List<MapEdge> list;
            if (!adj.TryGetValue(edge.FromMap, out list))
            {
                list = new List<MapEdge>();
                adj[edge.FromMap] = list;
            }
            list.Add(edge);
        }

        private static int ClampGender(int cgender)
        {
            if (cgender < 0) return 0;
            if (cgender > 2) return 2;
            return cgender;
        }
    }
}
