using System;
using System.Collections.Generic;
using System.Text;

namespace AutoGiamSM.ClientMod
{
    internal sealed class FutureNavigator
    {
        private readonly List<int> _maskedCalickMaps = new List<int>();
        private long _mapLoadedAtMs;
        private long _lastStepActionMs;
        private long _lastCapsuleUseMs;
        private int _lastCapsuleReturnMapId = -1;
        private bool _awaitingCapsuleScan;
        private long _capsuleScanStartMs;
        private int _pendingDestMapId = -1;
        private int _capsuleRejectedMapId = -1;
        private long _capsuleTimedOutUntilMs;

        private int _pendingNpcId = -1;
        private int _pendingNpcMenuIdx = -1;
        private string _pendingNpcCaption = string.Empty;
        private long _npcMenuSentMs;
        private int _sameMapRetries;
        private int _lastAttemptMapId = -1;

        public void ResetTrip()
        {
            _awaitingCapsuleScan = false;
            _capsuleRejectedMapId = -1;
            _capsuleTimedOutUntilMs = 0;
            _pendingNpcId = -1;
            _pendingNpcMenuIdx = -1;
            _pendingNpcCaption = string.Empty;
            _lastStepActionMs = 0;
            _sameMapRetries = 0;
            _lastAttemptMapId = -1;
        }

        public void ClearCalickMask() { _maskedCalickMaps.Clear(); }
        public void OnDisconnected() { ResetTrip(); }

        public void OnMapLoaded(long nowMs)
        {
            _mapLoadedAtMs = nowMs; _lastStepActionMs = 0; _pendingNpcId = -1;
            _awaitingCapsuleScan = false; _capsuleRejectedMapId = -1; _capsuleTimedOutUntilMs = 0;
            _sameMapRetries = 0; _lastAttemptMapId = TileMap.mapID;
            if (GameCanvas.menu != null && GameCanvas.menu.showMenu) GameCanvas.menu.doCloseMenu();
            ChatPopup.currChatPopup = null;
        }

        public void OnMapTransReceived(long nowMs)
        {
            if (!_awaitingCapsuleScan)
            {
                if (_capsuleTimedOutUntilMs > 0 && nowMs <= _capsuleTimedOutUntilMs)
                {
                    _capsuleTimedOutUntilMs = 0;
                    return;
                }
                if (GameCanvas.panel != null)
                {
                    GameCanvas.panel.setTypeMapTrans();
                    GameCanvas.panel.show();
                }
                return;
            }

            _awaitingCapsuleScan = false;
            _capsuleTimedOutUntilMs = 0;
            Char me = Char.myCharz();
            if (me == null || GameCanvas.panel == null || GameCanvas.panel.mapNames == null)
            {
                return;
            }

            int targetMap = _pendingDestMapId > 0 ? _pendingDestMapId : ModConfig.TargetMapId;
            MapPathResult path = FutureMapGraph.FindBestPath(
                TileMap.mapID,
                targetMap,
                me.cgender,
                _maskedCalickMaps,
                GameCanvas.panel.mapNames,
                TileMap.mapNames,
                _lastCapsuleReturnMapId,
                true,
                true);

            if (path.Found && path.UsedCapsule && path.CapsuleIndex >= 0)
            {
                _capsuleRejectedMapId = -1;
                _lastCapsuleReturnMapId = TileMap.mapID;
                _lastCapsuleUseMs = nowMs;
                Service.gI().requestMapSelect(path.CapsuleIndex);
                ModBridge.SendLog("INFO", "Capsule nhảy tới map " + path.CapsuleMapId + " (chỉ mục " + path.CapsuleIndex + ").");
            }
            else
            {
                // Capsule is not useful from this map; avoid re-polling useItem(-91) until map changes or trip resets.
                _capsuleRejectedMapId = TileMap.mapID;
            }
        }

        public void StepToward(int destMapId, bool useCapsule, int mapDelayMs, long nowMs)
        {
            if (destMapId <= 0 || TileMap.mapID == destMapId)
            {
                return;
            }

            Char me = Char.myCharz();
            if (me == null || me.isLockMove || Char.ischangingMap || Char.isLoadingMap)
            {
                return;
            }

            _pendingDestMapId = destMapId;

            if (_mapLoadedAtMs > 0 && (nowMs - _mapLoadedAtMs) < mapDelayMs)
            {
                return;
            }

            if (_awaitingCapsuleScan)
            {
                if ((nowMs - _capsuleScanStartMs) < FutureMapGraph.CapsulePanelWaitMs)
                {
                    return;
                }
                _awaitingCapsuleScan = false;
                _capsuleRejectedMapId = TileMap.mapID;
                _lastCapsuleUseMs = nowMs;
                _capsuleTimedOutUntilMs = nowMs + 15000L;
            }

            if (TryHandleOpenNpcMenu(nowMs))
            {
                return;
            }

            if ((nowMs - _lastStepActionMs) < 260L)
            {
                return;
            }

            bool stayInsideFuture = FutureMapGraph.IsFutureMap(TileMap.mapID) && FutureMapGraph.IsFutureMap(destMapId);
            bool capsuleReady = useCapsule &&
                !stayInsideFuture &&
                _capsuleRejectedMapId != TileMap.mapID &&
                FindCapsuleBagIndex(me) >= 0 &&
                (_lastCapsuleUseMs <= 0 || (nowMs - _lastCapsuleUseMs) >= FutureMapGraph.CapsuleCooldownMs);

            MapPathResult walkPath = FutureMapGraph.FindShortestPath(
                TileMap.mapID, destMapId, me.cgender, _maskedCalickMaps);

            if (capsuleReady && !FutureMapGraph.ShouldSkipCapsuleForShortWalk(TileMap.mapID, walkPath))
            {
                if (TryOpenSilentCapsule(me, nowMs))
                {
                    _lastStepActionMs = nowMs;
                    return;
                }
            }

            if (!walkPath.Found && _maskedCalickMaps.Count > 0)
            {
                _maskedCalickMaps.Clear();
                walkPath = FutureMapGraph.FindShortestPath(
                    TileMap.mapID, destMapId, me.cgender, _maskedCalickMaps);
            }

            if (!walkPath.Found || walkPath.Steps.Count == 0)
            {
                return;
            }

            _lastStepActionMs = nowMs;
            ExecuteEdge(me, walkPath.Steps[0], nowMs);
        }

        public void NudgePosition()
        {
            Char me = Char.myCharz();
            if (me == null) return;
            int offset = (me.cx > TileMap.pxw / 2) ? -48 : 48;
            int targetX = ClampX(me.cx + offset);
            TeleTo(targetX, FindGroundY(targetX, me.cy));
        }

        private bool TryHandleOpenNpcMenu(long nowMs)
        {
            if (_pendingNpcId < 0)
            {
                return false;
            }

            if (GameCanvas.menu != null && GameCanvas.menu.showMenu && GameCanvas.menu.menuItems != null)
            {
                int selected = FindMatchingMenuIndex(GameCanvas.menu.menuItems, _pendingNpcCaption, _pendingNpcMenuIdx);
                if (selected >= 0 && selected < GameCanvas.menu.menuItems.size())
                {
                    Service.gI().confirmMenu((short)_pendingNpcId, (sbyte)selected);
                    GameCanvas.menu.doCloseMenu();
                    ChatPopup.currChatPopup = null;
                    _pendingNpcId = -1;
                    return true;
                }
            }

            if ((nowMs - _npcMenuSentMs) < 750L)
            {
                return true;
            }

            // Fallback direct confirm if menu overlay wasn't opened
            Service.gI().confirmMenu((short)_pendingNpcId, (sbyte)_pendingNpcMenuIdx);
            if (GameCanvas.menu != null) GameCanvas.menu.doCloseMenu();
            ChatPopup.currChatPopup = null;
            _pendingNpcId = -1;
            return true;
        }

        private bool TryOpenSilentCapsule(Char me, long nowMs)
        {
            int bagIdx = FindCapsuleBagIndex(me);
            if (bagIdx < 0) return false;

            Item item = me.arrItemBag[bagIdx];
            sbyte slot = (sbyte)(item.indexUI >= 0 ? item.indexUI : bagIdx);
            _awaitingCapsuleScan = true;
            _capsuleScanStartMs = nowMs;
            Service.gI().useItem(0, 1, slot, -1);
            return true;
        }

        private static int FindCapsuleBagIndex(Char me)
        {
            if (me == null || me.arrItemBag == null) return -1;
            int normalIdx = -1;
            for (int i = 0; i < me.arrItemBag.Length; i++)
            {
                Item item = me.arrItemBag[i];
                if (item == null || item.template == null) continue;
                if (item.template.id == FutureMapGraph.ItemCapsuleVip) return i;
                if (item.template.id == FutureMapGraph.ItemCapsuleNormal && normalIdx < 0) normalIdx = i;
            }
            return normalIdx;
        }

        private void ExecuteEdge(Char me, MapEdge edge, long nowMs)
        {
            if (edge.Kind == MapStepKind.CalickMenu)
            {
                Npc calick = GameScr.findNPCInMap((short)FutureMapGraph.CalickNpcId);
                if (calick == null)
                {
                    if (!_maskedCalickMaps.Contains(TileMap.mapID))
                    {
                        _maskedCalickMaps.Add(TileMap.mapID);
                    }
                    if (_maskedCalickMaps.Count >= 3)
                    {
                        _maskedCalickMaps.Clear();
                    }
                    ModBridge.SendLog("INFO", "Không thấy Calick ở map " + TileMap.mapID + ", xoay vòng map khác.");
                    return;
                }
                OpenNpcEdge(me, calick, FutureMapGraph.CalickNpcId, edge.MenuIndex, edge.PortalCaption, nowMs);
                return;
            }

            if (edge.Kind == MapStepKind.NpcMenu)
            {
                Npc npc = GameScr.findNPCInMap((short)edge.NpcId);
                if (npc != null)
                {
                    OpenNpcEdge(me, npc, edge.NpcId, edge.MenuIndex, edge.PortalCaption, nowMs);
                }
                return;
            }

            Waypoint wp = FindWaypointForTarget(edge.ToMap);
            if (wp != null)
            {
                if (_lastAttemptMapId == TileMap.mapID) _sameMapRetries++;
                else { _lastAttemptMapId = TileMap.mapID; _sameMapRetries = 0; }

                int wx = (wp.minX + wp.maxX) / 2;
                int wy = wp.maxY > wp.minY + 24 ? (wp.minY + wp.maxY) / 2 : wp.maxY;
                if (_sameMapRetries >= 2)
                {
                    wx = (wp.maxX < 60) ? (wp.minX + 12) : (wp.maxX > TileMap.pxw - 60 ? wp.maxX - 12 : wx);
                    wy = FindGroundY(wx, wp.maxY);
                }
                if (edge.Kind == MapStepKind.SpecialMove && edge.TargetX > 0)
                {
                    wx = edge.TargetX;
                    wy = edge.TargetY > 0 ? edge.TargetY : FindGroundY(wx, wy);
                }
                me.mobFocus = null;
                me.npcFocus = null;
                me.charFocus = null;
                TeleTo(wx, wy);
                if (FutureMapGraph.IsOfflinePortal(TileMap.mapID, edge.ToMap, wp.isOffline))
                {
                    Service.gI().getMapOffline();
                    Char.ischangingMap = true;
                }
                else
                {
                    Service.gI().requestChangeMap();
                }
                return;
            }

            if (edge.Kind == MapStepKind.SpecialMove && edge.TargetX > 0)
            {
                TeleTo(edge.TargetX, edge.TargetY > 0 ? edge.TargetY : FindGroundY(edge.TargetX, me.cy));
                Service.gI().requestChangeMap();
            }
        }

        private void OpenNpcEdge(Char me, Npc npc, int npcId, int menuIdx, string caption, long nowMs)
        {
            TeleTo(npc.cx, FindGroundY(npc.cx, npc.cy));
            me.npcFocus = npc;
            _pendingNpcId = npcId;
            _pendingNpcMenuIdx = menuIdx;
            _pendingNpcCaption = caption ?? string.Empty;
            _npcMenuSentMs = nowMs;
            Service.gI().openMenu(npcId);
            if (npcId == FutureMapGraph.CalickNpcId && menuIdx >= 0)
            {
                Service.gI().confirmMenu((short)npcId, (sbyte)menuIdx);
                if (GameCanvas.menu != null) GameCanvas.menu.doCloseMenu();
                ChatPopup.currChatPopup = null;
                _pendingNpcId = -1;
            }
        }

        private static int FindMatchingMenuIndex(MyVector items, string caption, int fallbackIndex)
        {
            if (!string.IsNullOrEmpty(caption) && items != null)
            {
                for (int i = 0; i < items.size(); i++)
                {
                    Command cmd = items.elementAt(i) as Command;
                    if (cmd != null && !string.IsNullOrEmpty(cmd.caption) &&
                        cmd.caption.IndexOf(caption, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        return i;
                    }
                }
            }
            if (items != null && fallbackIndex >= 0 && fallbackIndex < items.size())
            {
                return fallbackIndex;
            }
            return 0;
        }

        private static string GetWaypointPopupName(Waypoint wp)
        {
            if (wp == null || wp.popup == null || wp.popup.says == null) return string.Empty;
            StringBuilder sb = new StringBuilder();
            for (int j = 0; j < wp.popup.says.Length; j++)
            {
                if (j > 0) sb.Append(' ');
                sb.Append(wp.popup.says[j]);
            }
            return sb.ToString().Trim();
        }

        private static Waypoint FindWaypointForTarget(int toMap)
        {
            if (TileMap.vGo == null || TileMap.vGo.size() == 0) return null;

            string targetName = (TileMap.mapNames != null && toMap >= 0 && toMap < TileMap.mapNames.Length)
                ? (TileMap.mapNames[toMap] ?? string.Empty).Trim()
                : string.Empty;

            Waypoint firstValid = null;
            int validCount = 0;

            // Pass 1: exact case-insensitive match
            for (int i = 0; i < TileMap.vGo.size(); i++)
            {
                Waypoint wp = TileMap.vGo.elementAt(i) as Waypoint;
                if (wp == null) continue;
                if (firstValid == null) firstValid = wp;
                validCount++;

                if (!string.IsNullOrEmpty(targetName))
                {
                    string popupName = GetWaypointPopupName(wp);
                    if (!string.IsNullOrEmpty(popupName) &&
                        string.Equals(popupName, targetName, StringComparison.OrdinalIgnoreCase))
                    {
                        return wp;
                    }
                }
            }

            // Pass 2: substring match
            if (!string.IsNullOrEmpty(targetName))
            {
                for (int i = 0; i < TileMap.vGo.size(); i++)
                {
                    Waypoint wp = TileMap.vGo.elementAt(i) as Waypoint;
                    if (wp == null) continue;
                    string popupName = GetWaypointPopupName(wp);
                    if (!string.IsNullOrEmpty(popupName) &&
                        (popupName.IndexOf(targetName, StringComparison.OrdinalIgnoreCase) >= 0 ||
                         (popupName.Length >= 3 && targetName.IndexOf(popupName, StringComparison.OrdinalIgnoreCase) >= 0)))
                    {
                        return wp;
                    }
                }
            }

            // Only fall back to firstValid on single-exit maps; never pick a blind portal on multi-portal maps.
            return validCount == 1 ? firstValid : null;
        }

        public static void TeleTo(int x, int y)
        {
            Char me = Char.myCharz();
            if (me == null) return;

            int tx = ClampX(x);
            int ty = y > 0 ? y : FindGroundY(tx, 24);

            me.currentMovePoint = null;
            if (me.vMovePoints != null) me.vMovePoints.removeAllElements();
            me.cvx = 0;
            me.cvy = 0;
            me.delayFall = 0;

            bool farMove = System.Math.Abs(me.cx - tx) >= 50 || System.Math.Abs(me.cy - ty) >= 50;
            if (farMove)
            {
                me.cx = tx;
                me.cy = ty;
                me.cxSend = -1;
                me.cySend = -1;
                Service.gI().charMove();

                me.cy = ty + 1;
                Service.gI().charMove();

                me.cy = ty;
                Service.gI().charMove();
            }
            else
            {
                me.cx = tx;
                me.cy = ty;
                Service.gI().charMove();
            }
        }

        public static int FindGroundY(int x, int startY)
        {
            int tx = ClampX(x);
            int y = startY > 24 ? startY - (startY % 24) : 24;
            for (int i = 0; i < 40; i++)
            {
                if (TileMap.tileTypeAt(tx, y, TileMap.T_TOP))
                {
                    return y;
                }
                y += 24;
                if (TileMap.pxh > 0 && y > TileMap.pxh)
                {
                    break;
                }
            }
            return startY > 24 ? startY : 240;
        }

        private static int ClampX(int x)
        {
            if (x < 24) return 24;
            if (TileMap.pxw > 48 && x > TileMap.pxw - 24) return TileMap.pxw - 24;
            return x;
        }
    }
}
