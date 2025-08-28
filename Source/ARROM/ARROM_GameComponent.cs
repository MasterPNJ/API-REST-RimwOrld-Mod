using Verse;
using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;


namespace ARROM
{
    public class ARROM_GameComponent : GameComponent
    {
        private int tickCounter = ARROM_Mod.Settings.refreshIntervalTicks - 1;

        private float _lastCacheRefreshRealtime = 0f;

        private static int _mainThreadId;
        private static readonly Queue<Action> _queue = new Queue<Action>();
        private static readonly object _lock = new object();


        public ARROM_GameComponent(Game _) : base()
        {
            // nothing
        }


        public override void FinalizeInit()
        {
            base.FinalizeInit();
            _mainThreadId = Thread.CurrentThread.ManagedThreadId;
            Server.Start();
        }

        private void DrainQueue()
        {
            while (true)
            {
                Action a = null;
                lock (_lock)
                {
                    if (_queue.Count == 0) break;
                    a = _queue.Dequeue();
                }
                try { a?.Invoke(); }
                catch (Exception ex) { Log.Error($"[ARROM] MainThread action error: {ex}"); }
            }
        }

        public override void GameComponentTick()
        {
            while (true)
            {
                Action a = null;
                lock (_lock)
                {
                    if (_queue.Count == 0) break;
                    a = _queue.Dequeue();
                }
                try { a?.Invoke(); }
                catch (Exception ex) { Log.Error($"[ARROM] MainThread action error: {ex}"); }
            }

            DrainQueue();

            tickCounter++;
            if (tickCounter >= ARROM_Mod.Settings.refreshIntervalTicks)
            {
                tickCounter = 0;
                Server.RefreshCache();
            }
        }

        public override void GameComponentUpdate()
        {
            DrainQueue();

            if (Current.ProgramState == ProgramState.Playing && Find.TickManager?.CurTimeSpeed == TimeSpeed.Paused)
            {
                float now = Time.realtimeSinceStartup;
                if (now - _lastCacheRefreshRealtime >= ARROM_Mod.Settings.refreshIntervalRealtimeSeconds)
                {
                    _lastCacheRefreshRealtime = now;
                    Server.RefreshCache();
                }
            }
        }

        private static void Enqueue(Action a)
        {
            lock (_lock) _queue.Enqueue(a);
        }

        public static void InvokeOnMainThread(Action a, int timeoutMs = 5000)
        {
            if (Current.Game == null || _mainThreadId == 0)
            {
                a();
                return;
            }

            if (Thread.CurrentThread.ManagedThreadId == _mainThreadId)
            {
                a();
                return;
            }

            Exception error = null;
            using (var ev = new ManualResetEventSlim(false))
            {
                Enqueue(() =>
                {
                    try { a(); }
                    catch (Exception ex) { error = ex; }
                    finally { ev.Set(); }
                });


                if (!ev.Wait(timeoutMs))
                    throw new TimeoutException("[ARROM] MainThread invoke timeout");
            }


            if (error != null) throw error;
        }
    }
}