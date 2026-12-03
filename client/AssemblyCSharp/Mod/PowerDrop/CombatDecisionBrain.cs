#nullable disable
using System;

namespace AutoGiamSM.ClientMod
{
    public enum CombatActionKind
    {
        WaitCooldown = 0,
        SelfAttack = 1,
        BaitXenCon = 2,
        RequestBlackFlag = 3
    }

    public sealed class SkillSnapshot
    {
        public int TemplateId;
        public int TemplateType;
        public int MaxPoint;
        public int Point;
        public int ManaUseType;
        public int ManaUse;
        public int CoolDownMs;
        public long LastUsedMs;
        public bool PaintCanNotUseSkill;
    }

    public sealed class MobSnapshot
    {
        public int MobId;
        public string Name = string.Empty;
        public int Hp;
        public int MaxHp;
        public int Status;
        public bool IsMobMe;
        public int X;
        public int Y;
    }

    public sealed class CombatDecision
    {
        public CombatActionKind Action;
        public int SkillTemplateId = -1;
        public int TargetMobId = -1;
        public int TargetX;
        public int TargetY;
        public bool IsWithinApproachRange;
        public string Reason = string.Empty;
    }

    public static class CombatDecisionBrain
    {
        public const int BlackFlagId = 8;
        public const long FlagRequestRateLimitMs = 1500L;
        public const long SelfAttackStallTimeoutMs = 3500L;
        public const int XenConApproachDistancePx = 28;

        public static int ComputeManaCost(int manaUseType, int manaUse, int mpFull)
        {
            if (manaUseType == 2) return 1;
            if (manaUseType == 1)
            {
                if (mpFull <= 0 || manaUse <= 0) return 0;
                return (int)((long)mpFull * manaUse / 100L);
            }
            return manaUse > 0 ? manaUse : 0;
        }

        public static bool CanRequestBlackFlag(int currentFlag, long nowMs, long lastFlagRequestMs)
        {
            if (currentFlag == BlackFlagId) return false;
            if (lastFlagRequestMs <= 0) return true;
            if (nowMs < lastFlagRequestMs) return true;
            return (nowMs - lastFlagRequestMs) >= FlagRequestRateLimitMs;
        }

        public static bool IsSkillReady(SkillSnapshot skill, int currentMp, int mpFull, long nowMs)
        {
            if (skill == null) return false;
            if (skill.TemplateType != 1) return false;
            if (skill.MaxPoint > 0 && skill.Point <= 0) return false;
            if (skill.PaintCanNotUseSkill) return false;

            int cost = ComputeManaCost(skill.ManaUseType, skill.ManaUse, mpFull);
            if (currentMp < cost) return false;

            if (skill.LastUsedMs > 0 && nowMs >= skill.LastUsedMs && (nowMs - skill.LastUsedMs) < skill.CoolDownMs)
            {
                return false;
            }
            return true;
        }

        public static bool HasAnyAttackSkillWithEnoughKi(SkillSnapshot[] skills, int currentMp, int mpFull)
        {
            if (skills == null) return false;
            for (int i = 0; i < skills.Length; i++)
            {
                SkillSnapshot s = skills[i];
                if (s == null || s.TemplateType != 1) continue;
                if (s.MaxPoint > 0 && s.Point <= 0) continue;
                int cost = ComputeManaCost(s.ManaUseType, s.ManaUse, mpFull);
                if (currentMp >= cost)
                {
                    return true;
                }
            }
            return false;
        }

        public static bool IsXenConName(string name)
        {
            if (name == null || name.Length == 0) return false;
            string lower = name.ToLowerInvariant();
            return lower.Contains("xên") || lower.Contains("xen");
        }

        public static bool IsWithinApproachThreshold(int playerX, int playerY, int targetX, int targetY)
        {
            long dx = (long)playerX - targetX;
            long dy = (long)playerY - targetY;
            return (dx * dx + dy * dy) <= ((long)XenConApproachDistancePx * XenConApproachDistancePx);
        }

        public static MobSnapshot FindNearestXenCon(MobSnapshot[] mobs, int playerX, int playerY)
        {
            if (mobs == null) return null;

            MobSnapshot best = null;
            long bestDistSq = long.MaxValue;

            for (int i = 0; i < mobs.Length; i++)
            {
                MobSnapshot m = mobs[i];
                if (m == null) continue;
                if (m.Status == 0 || m.Status == 1) continue;
                if (m.Hp <= 0 || m.IsMobMe) continue;
                if (!IsXenConName(m.Name)) continue;

                long dx = (long)playerX - m.X;
                long dy = (long)playerY - m.Y;
                long distSq = dx * dx + dy * dy;

                if (best == null || distSq < bestDistSq || (distSq == bestDistSq && m.MobId < best.MobId))
                {
                    best = m;
                    bestDistSq = distSq;
                }
            }
            return best;
        }

        public static CombatDecision DecideCombat(
            int currentFlag,
            int currentMp,
            int mpFull,
            SkillSnapshot[] skills,
            MobSnapshot[] mobs,
            int playerX,
            int playerY,
            long nowMs,
            bool selfAttackStalled)
        {
            if (currentFlag != BlackFlagId)
            {
                return new CombatDecision
                {
                    Action = CombatActionKind.RequestBlackFlag,
                    Reason = "Need black flag"
                };
            }

            if (selfAttackStalled || !HasAnyAttackSkillWithEnoughKi(skills, currentMp, mpFull))
            {
                MobSnapshot xen = FindNearestXenCon(mobs, playerX, playerY);
                if (xen != null)
                {
                    return new CombatDecision
                    {
                        Action = CombatActionKind.BaitXenCon,
                        TargetMobId = xen.MobId,
                        TargetX = xen.X,
                        TargetY = xen.Y,
                        IsWithinApproachRange = IsWithinApproachThreshold(playerX, playerY, xen.X, xen.Y),
                        Reason = selfAttackStalled ? "Self-attack stalled > 3.5s" : "Insufficient KI for attack skill"
                    };
                }

                return new CombatDecision
                {
                    Action = CombatActionKind.BaitXenCon,
                    TargetMobId = -1,
                    Reason = selfAttackStalled ? "Stalled, scanning for Xen con" : "No KI, scanning for Xen con"
                };
            }

            SkillSnapshot chosen = null;
            int chosenCost = int.MaxValue;
            if (skills != null)
            {
                for (int i = 0; i < skills.Length; i++)
                {
                    SkillSnapshot s = skills[i];
                    if (!IsSkillReady(s, currentMp, mpFull, nowMs)) continue;
                    int cost = ComputeManaCost(s.ManaUseType, s.ManaUse, mpFull);
                    if (chosen == null || cost < chosenCost)
                    {
                        chosen = s;
                        chosenCost = cost;
                    }
                }
            }

            if (chosen != null)
            {
                return new CombatDecision
                {
                    Action = CombatActionKind.SelfAttack,
                    SkillTemplateId = chosen.TemplateId,
                    Reason = "Attack skill ready"
                };
            }

            return new CombatDecision
            {
                Action = CombatActionKind.WaitCooldown,
                Reason = "Waiting for attack skill cooldown"
            };
        }
    }

    public sealed class SelfAttackStallTracker
    {
        private int _lastSelfAttackHp = -1;
        private long _lastHpDropMs;
        private bool _wasInSelfAttack;
        private bool _selfAttackStallLatched;

        public bool IsStallLatched { get { return _selfAttackStallLatched; } }

        public void Reset()
        {
            _wasInSelfAttack = false;
            _selfAttackStallLatched = false;
            _lastSelfAttackHp = -1;
            _lastHpDropMs = 0;
        }

        public bool UpdatePreDecision(int currentHp, bool isDead, long nowMs)
        {
            if (isDead)
            {
                Reset();
                return false;
            }

            if (_lastSelfAttackHp > 0 && currentHp < _lastSelfAttackHp)
            {
                _lastSelfAttackHp = currentHp;
                _lastHpDropMs = nowMs;
                _selfAttackStallLatched = false;
            }
            else if (_lastSelfAttackHp > 0 && currentHp > _lastSelfAttackHp)
            {
                _lastSelfAttackHp = currentHp;
            }

            if (_wasInSelfAttack &&
                _lastHpDropMs > 0 &&
                (nowMs - _lastHpDropMs) > CombatDecisionBrain.SelfAttackStallTimeoutMs)
            {
                _selfAttackStallLatched = true;
            }

            return _selfAttackStallLatched;
        }

        public void RecordPostDecision(CombatActionKind action, int currentHp, long nowMs)
        {
            if (action == CombatActionKind.SelfAttack || action == CombatActionKind.WaitCooldown)
            {
                if (!_wasInSelfAttack)
                {
                    _wasInSelfAttack = true;
                    _lastSelfAttackHp = currentHp;
                    _lastHpDropMs = nowMs;
                }
            }
            else
            {
                _wasInSelfAttack = false;
                if (!_selfAttackStallLatched)
                {
                    _lastSelfAttackHp = -1;
                    _lastHpDropMs = 0;
                }
            }
        }
    }
}
