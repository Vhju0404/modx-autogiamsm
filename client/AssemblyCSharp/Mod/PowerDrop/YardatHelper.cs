using System;
using System.Collections.Generic;

namespace AutoGiamSM.ClientMod
{
    internal sealed class YardatHelper
    {
        private const sbyte BagToBodyType = 4; // Panel.BAG_BODY
        private const long EquipCooldownMs = 3500L;
        private const long EquipLogCooldownMs = 15000L;
        private const long FriendFetchTimeoutMs = 4000L;
        private const long GotoCooldownMs = 3500L;
        private const long GotoFailBackoffMs = 20000L;

        private readonly HashSet<int> _confirmedFriends = new HashSet<int>();
        private readonly HashSet<int> _friendRequestSent = new HashSet<int>();

        private bool _friendListLoaded;
        private bool _awaitingSilentFriendList;
        private long _friendListReqMs;

        private long _lastEquipMs;
        private long _lastEquipLogMs;
        private long _lastGotoMs;
        private int _lastGotoTargetId;
        private int _gotoAttempts;
        private long _gotoBlockedUntilMs;
        private long _lastPopupClickMs;
        private long _lastFriendSendMs;

        public void OnMapLoaded(long nowMs)
        {
            if (_lastGotoTargetId > 0 && _lastGotoMs > 0 && (nowMs - _lastGotoMs) <= 8000L)
            {
                _confirmedFriends.Add(_lastGotoTargetId);
            }
            _gotoAttempts = 0;
        }

        public void OnDisconnected()
        {
            _gotoAttempts = 0;
            _gotoBlockedUntilMs = 0;
            _lastGotoTargetId = 0;
            _friendListLoaded = false;
            _awaitingSilentFriendList = false;
            _confirmedFriends.Clear();
            _friendRequestSent.Clear();
        }

        public bool OnFriendListReceived()
        {
            SyncFriendsFromPanel();
            _friendListLoaded = true;
            if (_awaitingSilentFriendList)
            {
                _awaitingSilentFriendList = false;
                InfoDlg.hide();
                return true; // Silent fetch: không bật Panel Bạn Bè che màn hình
            }
            return false;
        }

        public void OnSystemMessage(string text, long nowMs)
        {
            if (string.IsNullOrEmpty(text)) return;
            string low = text.ToLowerInvariant();
            if (low.Contains("đã có trong danh sách bạn") || low.Contains("da co trong danh sach ban") ||
                low.Contains("đã kết bạn") || low.Contains("da ket ban") ||
                low.Contains("đã thêm") && low.Contains("bạn"))
            {
                if (_lastGotoTargetId > 0) _confirmedFriends.Add(_lastGotoTargetId);
                SyncFriendsFromPanel();
                return;
            }
            if (low.Contains("không thể đến") || low.Contains("khong the den") ||
                low.Contains("chưa kết bạn") || low.Contains("chua ket ban") ||
                low.Contains("dịch chuyển") || low.Contains("cải trang"))
            {
                if (low.Contains("chưa kết bạn") || low.Contains("chua ket ban"))
                {
                    if (_lastGotoTargetId > 0)
                    {
                        _confirmedFriends.Remove(_lastGotoTargetId);
                        _friendRequestSent.Remove(_lastGotoTargetId);
                    }
                }
                _gotoBlockedUntilMs = nowMs + GotoFailBackoffMs;
                _gotoAttempts = 0;
            }
        }

        public void TickFriendPopup(long nowMs)
        {
            if (nowMs - _lastPopupClickMs < 600L) return;

            // Controller case 32 (OPEN_UI_CONFIRM) tạo ChatPopup trong Effect2.vEffect2 + GameCanvas.menu
            if (GameCanvas.menu != null && GameCanvas.menu.showMenu && GameCanvas.menu.menuItems != null)
            {
                string popupText = GetAllChatPopupText();
                bool isFriendPrompt =
                    popupText.IndexOf("kết bạn", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    popupText.IndexOf("ket ban", StringComparison.OrdinalIgnoreCase) >= 0;

                if (isFriendPrompt)
                {
                    for (int i = 0; i < GameCanvas.menu.menuItems.size(); i++)
                    {
                        Command cmd = GameCanvas.menu.menuItems.elementAt(i) as Command;
                        if (cmd != null && !string.IsNullOrEmpty(cmd.caption) &&
                            (cmd.caption.IndexOf("Đồng ý", StringComparison.OrdinalIgnoreCase) >= 0 ||
                             cmd.caption.IndexOf("Dong y", StringComparison.OrdinalIgnoreCase) >= 0))
                        {
                            _lastPopupClickMs = nowMs;
                            // Bắt buộc set menuSelectedItem = i trước khi performAction (case 11057 đọc menuSelectedItem!)
                            GameCanvas.menu.menuSelectedItem = i;
                            cmd.performAction();
                            GameCanvas.menu.showMenu = false;
                            Char.chatPopup = null;
                            ChatPopup.currChatPopup = null;
                            ChatPopup.serverChatPopUp = null;
                            InfoDlg.hide();
                            if (_lastGotoTargetId > 0) _confirmedFriends.Add(_lastGotoTargetId);
                            ModBridge.SendLog("INFO", "Đã tự động bấm 'Đồng ý' kết bạn.");
                            return;
                        }
                    }
                }
            }

            // Hoặc MsgDlg Yes/No chứa "kết bạn"
            if (GameCanvas.currentDialog == GameCanvas.msgdlg && GameCanvas.msgdlg != null && GameCanvas.msgdlg.info != null)
            {
                string joined = string.Join(" ", GameCanvas.msgdlg.info);
                if (joined.IndexOf("kết bạn", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    joined.IndexOf("ket ban", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    _lastPopupClickMs = nowMs;
                    if (GameCanvas.msgdlg.left != null) GameCanvas.msgdlg.left.performAction();
                    GameCanvas.endDlg();
                    ModBridge.SendLog("INFO", "Đã tự động xác nhận hộp thoại kết bạn.");
                }
            }
        }

        private static string GetAllChatPopupText()
        {
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            AppendPopupSays(sb, Char.chatPopup);
            AppendPopupSays(sb, ChatPopup.currChatPopup);
            AppendPopupSays(sb, ChatPopup.serverChatPopUp);
            if (Effect2.vEffect2 != null)
            {
                for (int i = 0; i < Effect2.vEffect2.size(); i++)
                {
                    ChatPopup cp = Effect2.vEffect2.elementAt(i) as ChatPopup;
                    if (cp != null) AppendPopupSays(sb, cp);
                }
            }
            return sb.ToString();
        }

        private static void AppendPopupSays(System.Text.StringBuilder sb, ChatPopup cp)
        {
            if (cp == null || cp.says == null) return;
            for (int i = 0; i < cp.says.Length; i++)
            {
                if (!string.IsNullOrEmpty(cp.says[i]))
                {
                    if (sb.Length > 0) sb.Append(' ');
                    sb.Append(cp.says[i]);
                }
            }
        }

        private void SyncFriendsFromPanel()
        {
            if (GameCanvas.panel == null || GameCanvas.panel.vFriend == null) return;
            for (int i = 0; i < GameCanvas.panel.vFriend.size(); i++)
            {
                InfoItem it = GameCanvas.panel.vFriend.elementAt(i) as InfoItem;
                if (it != null && it.charInfo != null && it.charInfo.charID > 0)
                {
                    _confirmedFriends.Add(it.charInfo.charID);
                }
            }
        }

        public bool IsKnownFriend(int charId)
        {
            if (charId <= 0) return false;
            if (_confirmedFriends.Contains(charId)) return true;
            SyncFriendsFromPanel();
            return _confirmedFriends.Contains(charId);
        }

        public void EnsureFriendedInZone(int anchorCharId, long nowMs)
        {
            if (anchorCharId <= 0) return;
            Char me = Char.myCharz();
            if (me != null && me.charID == anchorCharId) return;

            // Đã xác nhận là bạn bè -> KHÔNG BAO GIỜ gửi kết bạn nữa!
            if (IsKnownFriend(anchorCharId)) return;

            // Bước 1: Kiểm tra danh sách bạn bè thật từ server 1 lần (im lặng, không mở bảng)
            if (!_friendListLoaded)
            {
                if (!_awaitingSilentFriendList || (nowMs - _friendListReqMs) >= FriendFetchTimeoutMs)
                {
                    _awaitingSilentFriendList = true;
                    _friendListReqMs = nowMs;
                    Service.gI().friend(0, -1);
                }
                return;
            }

            // Bước 2: Đã tải vFriend xong và CHẮC CHẮN chưa là bạn bè -> gửi kết bạn ĐÚNG 1 LẦN (giãn cách 1.8s giữa nhiều acc)!
            if (_friendRequestSent.Contains(anchorCharId)) return;
            if ((nowMs - _lastFriendSendMs) < 1800L) return;

            _lastFriendSendMs = nowMs;
            _friendRequestSent.Add(anchorCharId);
            _gotoBlockedUntilMs = 0;
            _gotoAttempts = 0;
            Service.gI().friend(1, anchorCharId);
            ModBridge.SendLog("INFO", "Chưa có trong danh sách bạn bè — gửi kết bạn 1 lần với ID " + anchorCharId + ".");
        }

        public static bool IsYardatItem(Item item)
        {
            if (item == null || item.template == null) return false;
            if (item.template.type != Item.TYPE_HAIR) return false;

            string name = item.template.name;
            if (!string.IsNullOrEmpty(name))
            {
                string low = name.ToLowerInvariant();
                if (low.Contains("yardat") || low.Contains("yardart") || low.Contains("yadrat") ||
                    low.Contains("tập sự") || low.Contains("tap su"))
                {
                    return true;
                }
            }
            if (item.itemOption != null)
            {
                for (int i = 0; i < item.itemOption.Length; i++)
                {
                    ItemOption opt = item.itemOption[i];
                    if (opt == null) continue;
                    string s = opt.getOptionString();
                    if (string.IsNullOrEmpty(s)) continue;
                    string low = s.ToLowerInvariant();
                    if (low.Contains("dịch chuyển") || low.Contains("dich chuyen") ||
                        low.Contains("tức thời") || low.Contains("tuc thoi"))
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        public static bool IsWearingYardat(Char me)
        {
            if (me == null || me.arrItemBody == null) return false;
            if (me.arrItemBody.Length > Item.TYPE_HAIR && IsYardatItem(me.arrItemBody[Item.TYPE_HAIR])) return true;
            for (int i = 0; i < me.arrItemBody.Length; i++)
            {
                if (IsYardatItem(me.arrItemBody[i])) return true;
            }
            return false;
        }

        public static int FindYardatBagIndex(Char me)
        {
            if (me == null || me.arrItemBag == null) return -1;
            for (int i = 0; i < me.arrItemBag.Length; i++)
            {
                if (IsYardatItem(me.arrItemBag[i])) return i;
            }
            return -1;
        }

        public static bool HasAnyYardat(Char me)
        {
            return IsWearingYardat(me) || FindYardatBagIndex(me) >= 0;
        }

        public bool EnsureEquipped(Char me, long nowMs)
        {
            if (me == null) return false;
            if (IsWearingYardat(me)) return true;

            int idx = FindYardatBagIndex(me);
            if (idx < 0) return false;

            if (nowMs - _lastEquipMs >= EquipCooldownMs)
            {
                _lastEquipMs = nowMs;
                Service.gI().getItem(BagToBodyType, (sbyte)idx);
                if (nowMs - _lastEquipLogMs >= EquipLogCooldownMs)
                {
                    _lastEquipLogMs = nowMs;
                    ModBridge.SendLog("INFO", "Tự động mặc Cải trang Yardat (ô túi " + idx + ").");
                }
            }
            return false;
        }

        public bool TryTeleportToAnyAnchor(Char me, int primaryAnchorId, int[] kepCharIds, long nowMs)
        {
            int chosen = 0;
            if (primaryAnchorId > 0 && IsKnownFriend(primaryAnchorId))
            {
                chosen = primaryAnchorId;
            }
            if (chosen <= 0 && kepCharIds != null)
            {
                for (int i = 0; i < kepCharIds.Length; i++)
                {
                    if (kepCharIds[i] > 0 && (me == null || kepCharIds[i] != me.charID) && IsKnownFriend(kepCharIds[i]))
                    {
                        chosen = kepCharIds[i];
                        break;
                    }
                }
            }
            if (chosen <= 0)
            {
                chosen = primaryAnchorId;
            }
            return TryTeleportToAnchor(me, chosen, nowMs);
        }

        public bool TryTeleportToAnchor(Char me, int anchorCharId, long nowMs)
        {
            if (me == null || anchorCharId <= 0 || me.charID == anchorCharId) return false;
            if (Char.isLoadingMap || Char.ischangingMap || me.isTeleport) return false;
            if (nowMs < _gotoBlockedUntilMs) return false;
            if (!HasAnyYardat(me)) return false;

            if (!IsWearingYardat(me))
            {
                EnsureEquipped(me, nowMs);
                return true;
            }

            if (_gotoAttempts >= 2)
            {
                _gotoBlockedUntilMs = nowMs + GotoFailBackoffMs;
                _gotoAttempts = 0;
                return false;
            }

            if (nowMs - _lastGotoMs >= GotoCooldownMs)
            {
                _lastGotoMs = nowMs;
                _lastGotoTargetId = anchorCharId;
                _gotoAttempts++;
                Service.gI().gotoPlayer(anchorCharId);
            }
            return true;
        }
    }
}
