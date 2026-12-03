using System;

namespace AutoGiamSM.ClientMod
{
    /// <summary>
    /// Các lớp an toàn thực chiến 24/7: phát hiện Boss/PK trong khu cố định,
    /// tự xin đậu bang khi Acc Kẹp cạn đậu, và kiểm tra thông báo bảo trì hệ thống.
    /// </summary>
    internal static class PowerDropSafety
    {
        private const long AskBeanIntervalMs = 300000L; // 5 phút/lần
        private const long LowBeanWarnIntervalMs = 120000L;
        private static long _lastAskBeanMs;
        private static long _lastLowBeanWarnMs;
        private static long _lastMaintSentMs;

        public static void ResetTransient()
        {
            _lastLowBeanWarnMs = 0;
        }

        public static int CountBeans(Char me)
        {
            if (me == null || me.arrItemBag == null) return 0;
            int total = 0;
            for (int i = 0; i < me.arrItemBag.Length; i++)
            {
                Item it = me.arrItemBag[i];
                if (it != null && it.template != null && it.template.type == Item.TYPE_DAUTHAN)
                {
                    total += it.quantity;
                }
            }
            return total;
        }

        public static void TickKepClanBean(Char me, long nowMs)
        {
            if (me == null || !ModConfig.KepAutoAskClanBean) return;
            int beans = CountBeans(me);
            if (beans > 2) return;

            if (beans == 0 && (nowMs - _lastLowBeanWarnMs) >= LowBeanWarnIntervalMs)
            {
                _lastLowBeanWarnMs = nowMs;
                ModBridge.SendLog("WARN", "Acc Kẹp đã hết đậu thần trong túi!");
            }
            if (me.clan == null || me.clan.ID <= 0) return;
            if ((nowMs - _lastAskBeanMs) < AskBeanIntervalMs) return;

            _lastAskBeanMs = nowMs;
            try
            {
                Service.gI().clanMessage(1, string.Empty, -1);
                ModBridge.SendLog("INFO", "Acc Kẹp còn " + beans + " đậu — đã gửi xin đậu bang.");
            }
            catch { }
        }

        /// <summary>
        /// Kiểm tra trong khu hiện tại có Boss (charID &lt; 0 &amp;&amp; cTypePk == 5) hoặc người chơi PK thù địch không.
        /// Không tính đồng minh (đội hình Kẹp + Giảm SM trong cùng QLTK).
        /// </summary>
        public static bool DetectZoneThreat(Char me, PartySyncState party, out string threatName)
        {
            threatName = string.Empty;
            if (me == null || GameScr.vCharInMap == null) return false;
            int myId = me.charID;

            for (int i = 0; i < GameScr.vCharInMap.size(); i++)
            {
                Char ch = GameScr.vCharInMap.elementAt(i) as Char;
                if (ch == null || ch.me || ch.isDie || ch.cHP <= 0) continue;
                if (ch.isCopy || ch.IsPetOrMiniPet) continue;
                if (myId > 0 && ch.charID == -myId) continue;

                // Boss trong map (Xên Bọ Hung, Xên Con Boss, Black Goku, Siêu Bọ Hung...)
                if (ch.charID < 0 && ch.cTypePk == 5)
                {
                    threatName = !string.IsNullOrEmpty(ch.cName) ? ("Boss " + ch.cName) : "Boss";
                    return true;
                }

                // Người chơi PK thù địch (cờ đỏ / đồ sát / khác cờ), trừ đồng minh trong QLTK
                if (ch.charID > 0)
                {
                    if (party != null && party.IsManagedAlly(ch.charID, ch.cName)) continue;
                    bool hostile = (ch.cTypePk == 3) ||
                                   (ch.cFlag == 8) ||
                                   (me.cFlag != 0 && ch.cFlag != 0 && me.cFlag != ch.cFlag);
                    if (hostile)
                    {
                        threatName = !string.IsNullOrEmpty(ch.cName) ? ("PK " + ch.cName) : ("PK ID" + ch.charID);
                        return true;
                    }
                }
            }
            return false;
        }

        public static void CheckMaintenanceNotice(string text, long nowMs)
        {
            if (string.IsNullOrEmpty(text)) return;
            string low = text.ToLowerInvariant();
            bool isMaint = low.Contains("bảo trì") || low.Contains("bao tri") ||
                           low.Contains("nâng cấp máy chủ") || low.Contains("server sẽ tắt");
            if (!isMaint) return;

            // Bỏ qua thông báo bảo trì còn xa (> 2 phút), chỉ cắt khi <= 1 phút hoặc đã bảo trì ngay
            bool imminent = low.Contains("1 phút") || low.Contains("1 phut") ||
                            low.Contains("giây nữa") || low.Contains("giay nua") ||
                            low.Contains("sắp bảo trì") || low.Contains("sap bao tri");
            bool alreadyDown = low.Contains("đang bảo trì") || low.Contains("dang bao tri") ||
                               low.Contains("đang nâng cấp") || low.Contains("server bảo trì") ||
                               low.Contains("máy chủ bảo trì");
            if (!imminent && !alreadyDown) return;

            if (nowMs - _lastMaintSentMs < 15000L) return;
            _lastMaintSentMs = nowMs;
            ModBridge.SendServerMaint(imminent && !alreadyDown ? ("imminent|" + text) : text);
        }
    }
}
