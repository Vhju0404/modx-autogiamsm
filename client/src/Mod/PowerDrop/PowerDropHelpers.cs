using System;
using System.Collections.Generic;
using Mod.Core;

namespace Mod.PowerDrop;

public sealed class YardatHelper
{
    private readonly HashSet<int> _confirmedFriends = new();
    private readonly HashSet<int> _friendRequestSent = new();
    private bool _friendListLoaded;
    private long _friendListReqMs;
    private long _lastEquipMs;
    private long _lastGotoMs;
    private int _lastGotoTargetId;
    private int _gotoAttempts;
    private int _gotoTotalFails;
    private int _equipAttempts;
    private long _gotoBlockedUntilMs;
    private long _lastFriendSendMs;
    private long _lastPopupClickMs;
    public bool NeedFirstFriendWalk { get; private set; }

    public void OnMapLoaded(long nowMs)
    {
        if (_lastGotoTargetId > 0 && _lastGotoMs > 0 && (nowMs - _lastGotoMs) <= 8000L)
        {
            _confirmedFriends.Add(_lastGotoTargetId);
            NeedFirstFriendWalk = false;
            _gotoTotalFails = 0;
        }
        _gotoAttempts = 0;
        _equipAttempts = 0;
    }

    public void OnDisconnected()
    {
        _gotoAttempts = 0;
        _gotoTotalFails = 0;
        _equipAttempts = 0;
        _gotoBlockedUntilMs = 0;
        _lastGotoTargetId = 0;
        _friendListLoaded = false;
        NeedFirstFriendWalk = false;
        _confirmedFriends.Clear();
        _friendRequestSent.Clear();
    }

    public void OnServerText(string text, long nowMs)
    {
        if (string.IsNullOrEmpty(text)) return;
        string low = text.ToLowerInvariant();
        if (low.Contains("đã có trong danh sách bạn") || low.Contains("da co trong danh sach ban") ||
            low.Contains("đã kết bạn") || low.Contains("da ket ban"))
        {
            if (_lastGotoTargetId > 0) _confirmedFriends.Add(_lastGotoTargetId);
            NeedFirstFriendWalk = false;
            _gotoTotalFails = 0;
            SyncFriendsFromPanel();
            return;
        }
        if (low.Contains("không thể đến") || low.Contains("khong the den") ||
            low.Contains("chưa kết bạn") || low.Contains("chua ket ban"))
        {
            if (low.Contains("chưa kết bạn") || low.Contains("chua ket ban"))
            {
                if (_lastGotoTargetId > 0)
                {
                    _confirmedFriends.Remove(_lastGotoTargetId);
                    _friendRequestSent.Remove(_lastGotoTargetId);
                }
                NeedFirstFriendWalk = true;
            }
            _gotoBlockedUntilMs = nowMs + 15000L;
            _gotoAttempts = 0;
        }
    }

    public void TickFriendPopup(long nowMs)
    {
        if (nowMs - _lastPopupClickMs < 600L) return;
        if (GameCanvas.menu != null && GameCanvas.menu.showMenu && GameCanvas.menu.menuItems != null)
        {
            string popup = GetPopupText();
            if (popup.IndexOf("kết bạn", StringComparison.OrdinalIgnoreCase) >= 0 ||
                popup.IndexOf("ket ban", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                for (int i = 0; i < GameCanvas.menu.menuItems.size(); i++)
                {
                    if (GameCanvas.menu.menuItems.elementAt(i) is Command cmd && !string.IsNullOrEmpty(cmd.caption) &&
                        (cmd.caption.IndexOf("Đồng ý", StringComparison.OrdinalIgnoreCase) >= 0 ||
                         cmd.caption.IndexOf("Dong y", StringComparison.OrdinalIgnoreCase) >= 0))
                    {
                        _lastPopupClickMs = nowMs;
                        GameCanvas.menu.menuSelectedItem = i;
                        cmd.performAction();
                        GameCanvas.menu.showMenu = false;
                        InfoDlg.hide();
                        if (_lastGotoTargetId > 0) _confirmedFriends.Add(_lastGotoTargetId);
                        return;
                    }
                }
            }
        }
    }

    public void EnsureFriendedInZone(int anchorCharId, long nowMs)
    {
        if (anchorCharId <= 0) return;
        var me = global::Char.myCharz();
        if (me != null && me.charID == anchorCharId) return;
        if (IsKnownFriend(anchorCharId)) return;

        if (!_friendListLoaded)
        {
            SyncFriendsFromPanel();
            if (IsKnownFriend(anchorCharId)) { _friendListLoaded = true; return; }
            if (nowMs - _friendListReqMs >= 4000L)
            {
                _friendListReqMs = nowMs;
                _friendListLoaded = true;
                Service.gI().friend(0, -1);
            }
            return;
        }

        if (_friendRequestSent.Contains(anchorCharId) || nowMs - _lastFriendSendMs < 1800L) return;
        _lastFriendSendMs = nowMs;
        _friendRequestSent.Add(anchorCharId);
        NeedFirstFriendWalk = false;
        _gotoTotalFails = 0;
        _gotoBlockedUntilMs = 0;
        _gotoAttempts = 0;
        Service.gI().friend(1, anchorCharId);
    }

    public bool ShouldWaitForAnchor(global::Char me, PartySyncState party, bool victimUseYardat)
        => victimUseYardat && !NeedFirstFriendWalk && HasAnyYardat(me) && party != null && party.HasActiveKep;

    public bool TryTeleportToAnyAnchor(global::Char me, int primaryId, int[] kepIds, long nowMs)
    {
        int chosen = (primaryId > 0 && IsKnownFriend(primaryId)) ? primaryId : 0;
        if (chosen <= 0 && kepIds != null)
        {
            for (int i = 0; i < kepIds.Length; i++)
            {
                if (kepIds[i] > 0 && (me == null || kepIds[i] != me.charID) && IsKnownFriend(kepIds[i]))
                {
                    chosen = kepIds[i];
                    break;
                }
            }
        }
        if (chosen <= 0) chosen = primaryId;
        return TryTeleportToAnchor(me, chosen, nowMs);
    }

    public bool TryTeleportToAnchor(global::Char me, int anchorCharId, long nowMs)
    {
        if (me == null || anchorCharId <= 0 || me.charID == anchorCharId) return false;
        if (global::Char.isLoadingMap || global::Char.ischangingMap || me.isTeleport) return false;
        if (nowMs < _gotoBlockedUntilMs || !HasAnyYardat(me)) return false;

        if (!IsWearingYardat(me))
        {
            if (_equipAttempts >= 3)
            {
                _gotoBlockedUntilMs = nowMs + 20000L;
                _equipAttempts = 0;
                return false;
            }
            int idx = FindYardatBagIndex(me);
            if (idx < 0)
            {
                _gotoBlockedUntilMs = nowMs + 20000L;
                return false;
            }
            if (nowMs - _lastEquipMs >= 3500L)
            {
                _lastEquipMs = nowMs;
                _equipAttempts++;
                Service.gI().getItem(4, (sbyte)idx);
            }
            return true;
        }
        _equipAttempts = 0;
        if (_gotoAttempts >= 2)
        {
            _gotoBlockedUntilMs = nowMs + 12000L;
            _gotoAttempts = 0;
            if (++_gotoTotalFails >= 3) NeedFirstFriendWalk = true;
            return false;
        }
        if (nowMs - _lastGotoMs >= 3500L)
        {
            _lastGotoMs = nowMs;
            _lastGotoTargetId = anchorCharId;
            _gotoAttempts++;
            Service.gI().gotoPlayer(anchorCharId);
        }
        return true;
    }

    public static bool IsYardatItem(Item item)
    {
        if (item?.template == null || item.template.type != 5) return false;
        string name = item.template.name ?? "";
        string low = name.ToLowerInvariant();
        if (low.Contains("yardat") || low.Contains("yardart") || low.Contains("yadrat") || low.Contains("tập sự") || low.Contains("tap su"))
            return true;
        if (item.itemOption != null)
        {
            for (int i = 0; i < item.itemOption.Length; i++)
            {
                string s = item.itemOption[i]?.getOptionString() ?? "";
                string ls = s.ToLowerInvariant();
                if (ls.Contains("dịch chuyển") || ls.Contains("dich chuyen") || ls.Contains("tức thời") || ls.Contains("tuc thoi"))
                    return true;
            }
        }
        return false;
    }

    public static bool IsWearingYardat(global::Char me)
    {
        if (me?.arrItemBody == null) return false;
        for (int i = 0; i < me.arrItemBody.Length; i++) if (IsYardatItem(me.arrItemBody[i])) return true;
        return false;
    }

    public static int FindYardatBagIndex(global::Char me)
    {
        if (me?.arrItemBag == null) return -1;
        for (int i = 0; i < me.arrItemBag.Length; i++) if (IsYardatItem(me.arrItemBag[i])) return i;
        return -1;
    }

    public static bool HasAnyYardat(global::Char me) => IsWearingYardat(me) || FindYardatBagIndex(me) >= 0;

    private bool IsKnownFriend(int charId)
    {
        if (charId <= 0) return false;
        if (_confirmedFriends.Contains(charId)) return true;
        SyncFriendsFromPanel();
        return _confirmedFriends.Contains(charId);
    }

    private void SyncFriendsFromPanel()
    {
        if (GameCanvas.panel?.vFriend == null) return;
        for (int i = 0; i < GameCanvas.panel.vFriend.size(); i++)
        {
            if (GameCanvas.panel.vFriend.elementAt(i) is InfoItem it && it.charInfo != null && it.charInfo.charID > 0)
                _confirmedFriends.Add(it.charInfo.charID);
        }
    }

    private static string GetPopupText()
    {
        var sb = new System.Text.StringBuilder();
        AppendSays(sb, global::Char.chatPopup);
        AppendSays(sb, ChatPopup.currChatPopup);
        AppendSays(sb, ChatPopup.serverChatPopUp);
        return sb.ToString();
    }

    private static void AppendSays(System.Text.StringBuilder sb, ChatPopup cp)
    {
        if (cp?.says == null) return;
        for (int i = 0; i < cp.says.Length; i++) if (!string.IsNullOrEmpty(cp.says[i])) sb.Append(cp.says[i]).Append(' ');
    }
}

public static class ZoneSafety
{
    public static bool IsHomeMap(int mapId) => mapId == 21 || mapId == 22 || mapId == 23;

    public static int CountBeans(global::Char me)
    {
        if (me?.arrItemBag == null) return 0;
        int total = 0;
        for (int i = 0; i < me.arrItemBag.Length; i++)
        {
            var it = me.arrItemBag[i];
            if (it?.template != null && it.template.type == 6) total += it.quantity;
        }
        return total;
    }

    public static bool DetectZoneThreat(global::Char me, PartySyncState party, out string threatName)
    {
        threatName = "";
        if (me == null || GameScr.vCharInMap == null) return false;
        int myId = me.charID;
        for (int i = 0; i < GameScr.vCharInMap.size(); i++)
        {
            if (GameScr.vCharInMap.elementAt(i) is not global::Char ch) continue;
            if (ch.me || ch.isDie || ch.cHP <= 0 || ch.isCopy) continue;
            if (myId > 0 && ch.charID == -myId) continue;
            if (ch.charID < 0 && ch.cTypePk == 5)
            {
                threatName = !string.IsNullOrEmpty(ch.cName) ? ("Boss " + ch.cName) : "Boss";
                return true;
            }
            if (ch.charID > 0)
            {
                if (party != null && party.IsManagedAlly(ch.charID, ch.cName)) continue;
                bool hostile = ch.cTypePk == 3 || ch.cFlag == 8 || (me.cFlag != 0 && ch.cFlag != 0 && me.cFlag != ch.cFlag);
                if (hostile)
                {
                    threatName = !string.IsNullOrEmpty(ch.cName) ? ("PK " + ch.cName) : ("PK ID" + ch.charID);
                    return true;
                }
            }
        }
        return false;
    }

    public static int CountOtherPlayers(global::Char me)
    {
        if (GameScr.vCharInMap == null) return 0;
        int myId = me?.charID ?? 0;
        int n = 0;
        for (int i = 0; i < GameScr.vCharInMap.size(); i++)
        {
            if (GameScr.vCharInMap.elementAt(i) is not global::Char c) continue;
            if (c.me || c.charID <= 0 || (myId > 0 && c.charID == -myId) || c.isCopy || c.cTypePk == 5) continue;
            if (c.cName != null && (c.cName.StartsWith("$") || c.cName.StartsWith("#"))) continue;
            n++;
        }
        return n;
    }

    public static bool IsGoldItem(ItemTemplate tpl)
    {
        if (tpl == null) return false;
        return tpl.type == 9 || tpl.id == 76 || tpl.id == 188 || tpl.id == 189 || tpl.id == 190;
    }

    public static bool StepToGround(int x, int y)
        => GameOps.MoveToward(x, y, 96, snapFloor: true, exact: false);

    public static void TeleToGround(int x, int y)
    {
        var me = global::Char.myCharz();
        if (me == null) return;
        int dx = System.Math.Abs(me.cx - x);
        int dy = System.Math.Abs(me.cy - y);
        if (dx <= 48 && dy <= 48)
        {
            int maxW = System.Math.Max(24, TileMap.pxw - 2);
            int maxH = System.Math.Max(24, TileMap.pxh - 2);
            me.currentMovePoint = null;
            me.vMovePoints?.removeAllElements();
            me.cx = System.Math.Clamp(x, 24, maxW);
            me.cy = System.Math.Clamp(y, 24, maxH);
            Service.gI().charMove();
            return;
        }
        GameOps.MoveToward(x, y, 96, snapFloor: true, exact: false);
    }
}
