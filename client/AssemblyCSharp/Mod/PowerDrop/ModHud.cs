namespace AutoGiamSM.ClientMod
{
    public static class ModHud
    {
        private static long _lastRefreshMs;
        private static string _line1 = string.Empty;
        private static string _line2 = string.Empty;
        private static string _line3 = string.Empty;
        private static string _line4 = string.Empty;
        private static string _line5 = string.Empty;

        public static void Paint(mGraphics g)
        {
            if (!ModConfig.IsManaged || (!ModConfig.ShowHud && !ModConfig.BlackScreen) || g == null) return;
            if (GameCanvas.panel != null && GameCanvas.panel.isShow) return;
            if (GameCanvas.menu != null && GameCanvas.menu.showMenu) return;

            long now = mSystem.currentTimeMillis();
            if (now - _lastRefreshMs >= 350L || string.IsNullOrEmpty(_line1))
            {
                _lastRefreshMs = now;
                RefreshLines();
            }

            if (mFont.tahoma_7_yellow == null || mFont.tahoma_7_white == null || mFont.tahoma_7_grey == null)
            {
                return;
            }

            int x = 14;
            int y = 46;
            const int step = 11;
            int rows = string.IsNullOrEmpty(_line5) ? 4 : 5;
            int boxW = System.Math.Min(GameCanvas.w - 24, 240);
            int boxH = rows * step + 6;

            g.setColor(0, 0.55f);
            g.fillRect(x - 4, y - 3, boxW, boxH);

            mFont.tahoma_7_yellow.drawString(g, _line1, x, y, mFont.LEFT, mFont.tahoma_7_grey);
            y += step;
            mFont.tahoma_7_white.drawString(g, _line2, x, y, mFont.LEFT, mFont.tahoma_7_grey);
            y += step;
            mFont.tahoma_7_white.drawString(g, _line3, x, y, mFont.LEFT, mFont.tahoma_7_grey);
            y += step;
            mFont.tahoma_7_white.drawString(g, _line4, x, y, mFont.LEFT, mFont.tahoma_7_grey);
            if (!string.IsNullOrEmpty(_line5))
            {
                y += step;
                mFont.tahoma_7_yellow.drawString(g, _line5, x, y, mFont.LEFT, mFont.tahoma_7_grey);
            }
        }

        private static void RefreshLines()
        {
            Char me = Char.myCharz();
            AutomationSnapshot snap = ModHooks.Automation.GetSnapshot();
            string mapName = !string.IsNullOrEmpty(TileMap.mapName) ? TileMap.mapName : ("Map " + TileMap.mapID);
            int cx = me != null ? me.cx : 0;
            int cy = me != null ? me.cy : 0;

            _line1 = mapName + " [M" + TileMap.mapID + "] K" + TileMap.zoneID + " (" + cx + "," + cy + ") x" + ModConfig.GameSpeed.ToString("0.0");

            string roleTag = ModConfig.IsKepRole ? "Acc Kẹp" : (ModConfig.IsHomeTeleMode ? "Giảm Yardat" : "Giảm Namek");
            string stText = (snap != null && !string.IsNullOrEmpty(snap.StatusText)) ? snap.StatusText : "Chờ";
            _line2 = "[" + roleTag + (ModConfig.AutoEnabled ? "" : " - TẠM DỪNG") + "] " + stText;

            int hp = me != null ? me.cHP : 0;
            int hpMax = me != null ? me.cHPFull : 0;
            int mp = me != null ? me.cMP : 0;
            int mpMax = me != null ? me.cMPFull : 0;
            string yardatTag = YardatHelper.IsWearingYardat(me) ? "Mặc" : (YardatHelper.FindYardatBagIndex(me) >= 0 ? "Túi" : "Không");
            _line3 = "HP: " + FormatCompact(hp) + "/" + FormatCompact(hpMax) + " - KI: " + FormatCompact(mp) + "/" + FormatCompact(mpMax) + " - Yardat: " + yardatTag;

            long curPower = snap != null && snap.CurrentPower > 0 ? snap.CurrentPower : (me != null ? me.cPower : 0);
            long redPower = snap != null ? snap.ReducedPower : 0;
            int deaths = snap != null ? snap.DeathCount : 0;
            int dam = me != null ? me.cDamFull : 0;
            int def = me != null ? me.cDefull : 0;
            int crit = me != null ? me.cCriticalFull : 0;

            if (ModConfig.IsKepRole)
            {
                _line4 = "SM: " + FormatCompact(curPower) + " - SĐ: " + FormatCompact(dam) + " - Giáp: " + def + " - CM: " + crit + "%";
                string healText = (snap != null && snap.HealReady)
                    ? "Sẵn sàng"
                    : (snap != null && snap.HealCdMs > 0 ? ("Hồi " + ((snap.HealCdMs + 999) / 1000) + "s") : "Chưa sẵn");
                _line5 = "Trị thương: " + healText + " - AFK: " + ModConfig.KepAntiAfkMode + " - Đậu: " + CountBeans(me);
            }
            else
            {
                string redLabel = redPower > 0 ? ("-" + FormatCompact(redPower)) : "0";
                _line4 = "SM: " + FormatCompact(curPower) + " (" + redLabel + ", " + deaths + " lần) - SĐ: " + FormatCompact(dam);
                _line5 = "Đích: M" + ModConfig.TargetMapId + " K" + ModConfig.TargetZoneId + " (" + ModConfig.VictimX + "," + ModConfig.VictimY + ")";
            }
        }

        private static int CountBeans(Char me)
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

        private static string FormatCompact(long value)
        {
            if (value >= 1000000000L) return (value / 1000000000D).ToString("0.##") + " tỷ";
            if (value >= 1000000L) return (value / 1000000D).ToString("0.##") + " tr";
            if (value >= 1000L) return (value / 1000D).ToString("0.#") + "k";
            return value.ToString();
        }
    }
}
