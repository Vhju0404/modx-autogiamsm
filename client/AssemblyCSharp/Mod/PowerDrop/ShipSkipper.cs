namespace AutoGiamSM.ClientMod
{
    internal sealed class ShipSkipper
    {
        public bool OnTransportShow()
        {
            Char me = Char.myCharz();
            int luong = me != null ? me.checkLuong() : 0;
            int transportType = TransportScr.gI() != null ? TransportScr.gI().type : 0;
            bool allowPaidSkip = ModConfig.IsKepRole ? ModConfig.KepFastFuture : ModConfig.FastFutureShip;
            return ShipSkipRules.ShouldFastFutureShip(transportType, allowPaidSkip, luong);
        }

        public bool OnTeleportDepart(sbyte kind)
        {
            if (!ModConfig.AutoEnabled && !PowerDropController.IsManualTravelActive) return false;
            if (!ShipSkipRules.ShouldSkipDepart(kind)) return false;

            Controller.isStopReadMessage = false;
            GameScr.lockTick = 0;
            Char me = Char.myCharz();
            if (me != null)
            {
                me.isTeleport = false;
                me.show();
            }
            return true;
        }

        public bool OnTeleportArrive(sbyte teleportType)
        {
            if (!ModConfig.AutoEnabled && !PowerDropController.IsManualTravelActive) return false;
            if (!ShipSkipRules.ShouldSkipArrive(teleportType)) return false;

            Char me = Char.myCharz();
            if (me != null)
            {
                me.isTeleport = false;
                me.cy = FutureNavigator.FindGroundY(me.cx, 24);
                Service.gI().charMove();
            }
            Controller.isStopReadMessage = false;
            GameScr.lockTick = 0;
            return true;
        }

        public bool TrySkipTeleportPod(Teleport tp)
        {
            if (tp == null || (!ModConfig.AutoEnabled && !PowerDropController.IsManualTravelActive)) return false;
            if (!ShipSkipRules.ShouldSkipPod(tp.isMe)) return false;

            Teleport.vTeleport.removeElement(tp);
            Char me = Char.myCharz();
            if (me != null)
            {
                me.isTeleport = false;
                if (me.cy <= 10)
                {
                    me.cy = FutureNavigator.FindGroundY(me.cx, 24);
                    Service.gI().charMove();
                }
            }
            Controller.isStopReadMessage = false;
            GameScr.lockTick = 0;
            return true;
        }
    }
}
