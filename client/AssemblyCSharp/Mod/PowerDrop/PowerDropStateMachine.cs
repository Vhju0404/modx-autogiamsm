#nullable disable
namespace AutoGiamSM.ClientMod
{
    public enum PowerDropState
    {
        Idle = 0,
        Paused = 1,
        TravelFuture = 2,
        SelectingZone = 3,
        FlagBlack = 4,
        Suicide = 5,
        AtXenCon = 6,
        ReturningHome = 7,
        TargetReached = 8
    }

    public sealed class FsmInput
    {
        public long NowMs;
        public bool InGame;
        public bool HasCaptcha;
        public bool TargetReached;
        public bool AutoEnabled;
        public bool ManualGoMapActive;
        public int ManualGoMapId;
        public int TargetMapId;
        public int MapId;
        public int ZoneId;
        public int PosX;
        public int PosY;
        public int Hp;
        public int Mp;
        public int MpFull;
        public int StatusMe;
        public bool IsDead;
        public bool IsMapLoading;
        public bool IsTeleporting;
        public bool IsStopReadMessage;
        public int CFlag;
        public int OtherPlayers;
        public int MaxOtherPlayers;
        public bool EatChickenAtHome;
        public bool HasChickenLegAtHome;
        public bool NeedZoneSwitch;
        public bool CombatSelfAttackStalled;
        public CombatActionKind CombatAction;
    }

    public sealed class FsmOutput
    {
        public PowerDropState State;
        public string StateName = "Idle";
        public string StateShortLabel = "Cho";
        public string StatusCode = "IDLE";
        public string StatusText = "Đã vào game (Tắt Auto)";
        public bool StateChanged;
        public string TransitionLog = string.Empty;

        public bool ShouldStopAuto;
        public bool CompletedManualGoMap;
        public bool ShouldPickChickenLeg;
        public bool ShouldReturnTown;
        public bool ShouldSwitchZone;
        public bool TripResetRequested;
        public bool StepRecoveryRequested;
        public bool ZoneRescanRequested;
        public bool PositionNudgeRequested;
        public bool CircuitBreakerTripped;
        public int ActiveDestinationMapId;
    }

    public sealed class PowerDropStateMachine
    {
        public const long TripTimeoutMs = 90000L;
        public const long MapStuckTimeoutMs = 15000L;
        public const long ZoneSwitchTimeoutMs = 12000L;
        public const long FlagTimeoutMs = 10000L;
        public const long StuckAliveZoneSwitchMs = 45000L;
        public const long ReturnHomeDelayMs = 500L;
        public const long ReturnHomeRetryMs = 15000L;
        public const long ChickenPickTimeoutMs = 4000L;
        public const long CircuitBreakerCooldownMs = 10000L;
        public const int MaxConsecutiveFailures = 5;
        public const int StuckPositionThreshold = 3;

        private PowerDropState _state = PowerDropState.Idle;
        private long _stateEnteredMs;
        private long _travelTripStartedMs;
        private int _lastTravelMapId = -1;
        private long _lastTravelMapChangedMs;
        private long _diedAtMs;
        private long _lastReturnTownSentMs;
        private long _chickenStartedMs;
        private bool _chickenTimedOut;
        private long _aliveInTargetMapSinceMs;
        private int _lastPosX = int.MinValue;
        private int _lastPosY = int.MinValue;
        private int _stuckPosCount;
        private int _consecutiveFailures;
        private long _circuitOpenUntilMs;

        public PowerDropState CurrentState { get { return _state; } }
        public int ConsecutiveFailures { get { return _consecutiveFailures; } }
        public bool IsCircuitOpen { get { return _circuitOpenUntilMs > 0; } }

        public void ResetWatchdogs(long nowMs)
        {
            _travelTripStartedMs = nowMs;
            _lastTravelMapId = -1;
            _lastTravelMapChangedMs = nowMs;
            _aliveInTargetMapSinceMs = 0;
            _stuckPosCount = 0;
            _consecutiveFailures = 0;
            _circuitOpenUntilMs = 0;
            _chickenStartedMs = 0;
            _chickenTimedOut = false;
        }

        public void MarkDied(long nowMs)
        {
            _diedAtMs = nowMs;
            _lastReturnTownSentMs = 0;
            _aliveInTargetMapSinceMs = 0;
            _chickenStartedMs = 0;
            _chickenTimedOut = false;
        }

        public FsmOutput Evaluate(FsmInput input)
        {
            FsmOutput outVal = new FsmOutput();
            if (input == null)
            {
                ApplyLabels(PowerDropState.Idle, false, outVal);
                return outVal;
            }

            long now = input.NowMs;

            // P0: Safety / Control
            if (!input.InGame)
            {
                return TransitionTo(PowerDropState.Idle, "Not in game", input, outVal);
            }

            if (input.HasCaptcha)
            {
                ApplyLabels(PowerDropState.Paused, true, outVal);
                RecordTransitionIfChanged(PowerDropState.Paused, "CAPTCHA detected", input, outVal);
                return outVal;
            }

            if (input.TargetReached)
            {
                if (input.AutoEnabled)
                {
                    outVal.ShouldStopAuto = true;
                    return TransitionTo(PowerDropState.TargetReached, "Target power reached", input, outVal);
                }
                if (!input.ManualGoMapActive)
                {
                    ResetWatchdogs(now);
                    return TransitionTo(PowerDropState.TargetReached, "Target power reached", input, outVal);
                }
            }

            if (!input.AutoEnabled && !input.ManualGoMapActive)
            {
                ResetWatchdogs(now);
                return TransitionTo(PowerDropState.Idle, "Auto disabled", input, outVal);
            }

            // Circuit breaker cooldown check (Layer 3)
            if (_circuitOpenUntilMs > 0)
            {
                if (now < _circuitOpenUntilMs)
                {
                    return TransitionTo(PowerDropState.Paused, "Circuit breaker cooldown", input, outVal);
                }
                _circuitOpenUntilMs = 0;
                _consecutiveFailures = 0;
                _travelTripStartedMs = now;
                _lastTravelMapChangedMs = now;
            }

            if (input.IsMapLoading || input.IsTeleporting || input.IsStopReadMessage)
            {
                ApplyLabels(_state, false, outVal);
                outVal.ActiveDestinationMapId = input.ManualGoMapActive ? input.ManualGoMapId : input.TargetMapId;
                return outVal;
            }

            // P1: Death / Return Home
            if (input.AutoEnabled && (input.IsDead || input.Hp <= 0 || input.StatusMe == 5))
            {
                if (_diedAtMs <= 0)
                {
                    _diedAtMs = now;
                }
                if ((now - _diedAtMs) >= ReturnHomeDelayMs &&
                    (_lastReturnTownSentMs <= 0 || (now - _lastReturnTownSentMs) >= ReturnHomeRetryMs))
                {
                    _lastReturnTownSentMs = now;
                    outVal.ShouldReturnTown = true;
                }
                _aliveInTargetMapSinceMs = 0;
                _travelTripStartedMs = 0;
                return TransitionTo(PowerDropState.ReturningHome, "Player dead", input, outVal);
            }
            _diedAtMs = 0;
            _lastReturnTownSentMs = 0;

            // Manual go_map check (works even when AutoEnabled == false or TargetReached)
            if (input.ManualGoMapActive)
            {
                if (input.MapId == input.ManualGoMapId)
                {
                    outVal.CompletedManualGoMap = true;
                    PowerDropState arrivalState = input.TargetReached ? PowerDropState.TargetReached : PowerDropState.Idle;
                    return TransitionTo(arrivalState, "Manual go_map arrived", input, outVal);
                }
                return EvaluateTravel(input.ManualGoMapId, input, outVal);
            }

            // P2: Home chicken-leg guard & Travel to TargetMap
            if (FutureMapGraph.IsHomeMap(input.MapId))
            {
                if (input.EatChickenAtHome && input.HasChickenLegAtHome && !_chickenTimedOut)
                {
                    if (_chickenStartedMs <= 0) _chickenStartedMs = now;
                    if ((now - _chickenStartedMs) < ChickenPickTimeoutMs)
                    {
                        outVal.ShouldPickChickenLeg = true;
                        return TransitionTo(PowerDropState.ReturningHome, "Picking chicken leg at home", input, outVal);
                    }
                    _chickenTimedOut = true;
                }
            }
            else
            {
                _chickenStartedMs = 0;
                _chickenTimedOut = false;
            }

            if (input.MapId != input.TargetMapId)
            {
                _aliveInTargetMapSinceMs = 0;
                return EvaluateTravel(input.TargetMapId, input, outVal);
            }

            // Arrived at TargetMap: reset travel watchdogs
            _travelTripStartedMs = 0;
            _lastTravelMapId = -1;

            if (_aliveInTargetMapSinceMs <= 0)
            {
                _aliveInTargetMapSinceMs = now;
            }

            // P2/P3: Zone Crowd Check + 45s stuck-alive zone switch
            if (input.NeedZoneSwitch)
            {
                outVal.ShouldSwitchZone = true;
                FsmOutput zoneOut = TransitionTo(PowerDropState.SelectingZone, "Zone crowded", input, outVal);
                if ((now - _stateEnteredMs) >= ZoneSwitchTimeoutMs)
                {
                    zoneOut.ZoneRescanRequested = true;
                    _stateEnteredMs = now;
                    RecordFailure(now, zoneOut);
                }
                return zoneOut;
            }

            if ((now - _aliveInTargetMapSinceMs) >= StuckAliveZoneSwitchMs)
            {
                _aliveInTargetMapSinceMs = now;
                outVal.ShouldSwitchZone = true;
                outVal.ZoneRescanRequested = true;
                return TransitionTo(PowerDropState.SelectingZone, "Stuck alive > 45s", input, outVal);
            }

            // P4: Combat
            if (input.CFlag != CombatDecisionBrain.BlackFlagId)
            {
                FsmOutput flagOut = TransitionTo(PowerDropState.FlagBlack, "Enabling black flag", input, outVal);
                if ((now - _stateEnteredMs) >= FlagTimeoutMs)
                {
                    _stateEnteredMs = now;
                    RecordFailure(now, flagOut);
                }
                return flagOut;
            }

            _consecutiveFailures = 0;

            if (input.CombatAction == CombatActionKind.BaitXenCon || input.CombatSelfAttackStalled)
            {
                UpdateStuckPosition(input.PosX, input.PosY);
                if (_stuckPosCount >= StuckPositionThreshold)
                {
                    _stuckPosCount = 0;
                    outVal.PositionNudgeRequested = true;
                }
                string reason = input.CombatSelfAttackStalled ? "Self-attack stalled > 3.5s" : "Insufficient KI";
                return TransitionTo(PowerDropState.AtXenCon, reason, input, outVal);
            }

            _stuckPosCount = 0;
            return TransitionTo(PowerDropState.Suicide, "Self-attack active", input, outVal);
        }

        private FsmOutput EvaluateTravel(int destMapId, FsmInput input, FsmOutput outVal)
        {
            long now = input.NowMs;
            outVal.ActiveDestinationMapId = destMapId;

            if (_travelTripStartedMs <= 0) _travelTripStartedMs = now;
            if (_lastTravelMapId != input.MapId)
            {
                _lastTravelMapId = input.MapId;
                _lastTravelMapChangedMs = now;
                _stuckPosCount = 0;
            }

            UpdateStuckPosition(input.PosX, input.PosY);
            if (_stuckPosCount >= StuckPositionThreshold)
            {
                _stuckPosCount = 0;
                outVal.PositionNudgeRequested = true;
            }

            if ((now - _travelTripStartedMs) >= TripTimeoutMs)
            {
                _travelTripStartedMs = now;
                _lastTravelMapChangedMs = now;
                outVal.TripResetRequested = true;
                RecordFailure(now, outVal);
            }
            else if ((now - _lastTravelMapChangedMs) >= MapStuckTimeoutMs)
            {
                _lastTravelMapChangedMs = now;
                outVal.StepRecoveryRequested = true;
                RecordFailure(now, outVal);
            }

            if (outVal.CircuitBreakerTripped)
            {
                return TransitionTo(PowerDropState.Paused, "Travel circuit breaker tripped", input, outVal);
            }

            return TransitionTo(PowerDropState.TravelFuture, "Traveling to M" + destMapId, input, outVal);
        }

        private void UpdateStuckPosition(int x, int y)
        {
            if (_lastPosX == x && _lastPosY == y)
            {
                _stuckPosCount++;
            }
            else
            {
                _lastPosX = x;
                _lastPosY = y;
                _stuckPosCount = 0;
            }
        }

        private void RecordFailure(long now, FsmOutput outVal)
        {
            _consecutiveFailures++;
            if (_consecutiveFailures >= MaxConsecutiveFailures)
            {
                _circuitOpenUntilMs = now + CircuitBreakerCooldownMs;
                outVal.CircuitBreakerTripped = true;
            }
        }

        private FsmOutput TransitionTo(PowerDropState next, string reason, FsmInput input, FsmOutput outVal)
        {
            ApplyLabels(next, false, outVal);
            RecordTransitionIfChanged(next, reason, input, outVal);
            return outVal;
        }

        private void RecordTransitionIfChanged(PowerDropState next, string reason, FsmInput input, FsmOutput outVal)
        {
            if (_state != next)
            {
                PowerDropState prev = _state;
                _state = next;
                _stateEnteredMs = input.NowMs;
                outVal.StateChanged = true;
                outVal.TransitionLog = string.Concat(
                    "[STATE: ", prev.ToString(), " -> ", next.ToString(),
                    "] reason=", reason,
                    " map=", input.MapId.ToString(),
                    " pos=(", input.PosX.ToString(), ",", input.PosY.ToString(), ")",
                    " hp=", input.Hp.ToString());
            }
        }

        private static void ApplyLabels(PowerDropState state, bool isCaptcha, FsmOutput outVal)
        {
            outVal.State = state;
            outVal.StateName = state.ToString();
            switch (state)
            {
                case PowerDropState.Paused:
                    outVal.StatusCode = "PAUSED";
                    outVal.StateShortLabel = "Tam dung";
                    outVal.StatusText = isCaptcha
                        ? "Phát hiện CAPTCHA — chờ xử lý thủ công"
                        : "Tạm dừng auto";
                    break;
                case PowerDropState.TravelFuture:
                    outVal.StatusCode = "TRAVEL_FUTURE";
                    outVal.StateShortLabel = "Di TL";
                    outVal.StatusText = "Đang chuyển map qua Tương Lai...";
                    break;
                case PowerDropState.SelectingZone:
                    outVal.StatusCode = "SELECTING_ZONE";
                    outVal.StateShortLabel = "Chon K";
                    outVal.StatusText = "Đang tìm khu vắng...";
                    break;
                case PowerDropState.FlagBlack:
                    outVal.StatusCode = "FLAG_BLACK";
                    outVal.StateShortLabel = "Co den";
                    outVal.StatusText = "Đang bật cờ đen...";
                    break;
                case PowerDropState.Suicide:
                    outVal.StatusCode = "SUICIDE";
                    outVal.StateShortLabel = "Tu danh";
                    outVal.StatusText = "Cờ đen → Tự đánh bản thân";
                    break;
                case PowerDropState.AtXenCon:
                    outVal.StatusCode = "AT_XEN_CON";
                    outVal.StateShortLabel = "Xen con";
                    outVal.StatusText = "Đang áp sát Xên con (thiếu KI)";
                    break;
                case PowerDropState.ReturningHome:
                    outVal.StatusCode = "RETURNING_HOME";
                    outVal.StateShortLabel = "Ve nha";
                    outVal.StatusText = "Đang về nhà (không ăn đùi gà)...";
                    break;
                case PowerDropState.TargetReached:
                    outVal.StatusCode = "TARGET_REACHED";
                    outVal.StateShortLabel = "Dat moc";
                    outVal.StatusText = "Hoàn thành (Đạt mốc SM)";
                    break;
                default:
                    outVal.StatusCode = "IDLE";
                    outVal.StateShortLabel = "Cho";
                    outVal.StatusText = "Đã vào game (Tắt Auto)";
                    break;
            }
        }
    }
}
