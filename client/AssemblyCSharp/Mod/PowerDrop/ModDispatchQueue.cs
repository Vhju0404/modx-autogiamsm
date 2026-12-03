using System;
using System.Collections.Generic;

namespace AutoGiamSM.ClientMod
{
    public static class ModDispatchQueue
    {
        private const int MaxCapacity = 128;
        private static readonly object QueueLock = new object();
        private static readonly Queue<Action> Pending = new Queue<Action>();

        public static void Enqueue(Action action)
        {
            if (action == null)
            {
                return;
            }
            lock (QueueLock)
            {
                if (Pending.Count >= MaxCapacity)
                {
                    Pending.Dequeue();
                }
                Pending.Enqueue(action);
            }
        }

        public static int Drain(int maxPerTick)
        {
            if (maxPerTick <= 0)
            {
                maxPerTick = 8;
            }

            int executed = 0;
            while (executed < maxPerTick)
            {
                Action next = null;
                lock (QueueLock)
                {
                    if (Pending.Count == 0)
                    {
                        break;
                    }
                    next = Pending.Dequeue();
                }

                if (next != null)
                {
                    try
                    {
                        next();
                    }
                    catch
                    {
                    }
                    executed++;
                }
            }
            return executed;
        }

        public static void Clear()
        {
            lock (QueueLock)
            {
                Pending.Clear();
            }
        }
    }
}
