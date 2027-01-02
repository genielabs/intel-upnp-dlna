/*
Copyright 2006 - 2010 Intel Corporation

Licensed under the Apache License, Version 2.0 (the "License");
you may not use this file except in compliance with the License.
You may obtain a copy of the License at

   http://www.apache.org/licenses/LICENSE-2.0

Unless required by applicable law or agreed to in writing, software
distributed under the License is distributed on an "AS IS" BASIS,
WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
See the License for the specific language governing permissions and
limitations under the License.
*/

using System;
using System.Collections;
using OpenSource.Utilities;
using System.Diagnostics;
using System.Threading;

namespace OpenSource.UPnP
{
    /// <summary>
    /// This class keeps track of many timers at once. The users can setup one
    /// timer per object it passes in. The class will call back at the right
    /// moment with the reference to the object on which the timer was setup.
    /// </summary>
    public sealed class LifeTimeMonitor
    {
        private readonly SortedList MonitorList = new SortedList();
        private readonly object MonitorLock = new object();
        private readonly Timer timer;
        private bool dispatching;

        public delegate void LifeTimeHandler(LifeTimeMonitor sender, object obj);

        private readonly WeakEvent OnExpiredEvent = new WeakEvent();

        /// <summary>
        /// Triggered when the lifetime duration passes
        /// </summary>
        public event LifeTimeHandler OnExpired
        {
            add
            {
                OnExpiredEvent.Register(value);
            }
            remove
            {
                OnExpiredEvent.UnRegister(value);
            }
        }

        public LifeTimeMonitor()
        {
            // Periodic users can store themselves as keys. Do not root their
            // entire object graph through the runtime timer queue.
            timer = new Timer(Tick, new WeakReference<LifeTimeMonitor>(this),
                Timeout.Infinite, Timeout.Infinite);
        }

        private static void Tick(object state)
        {
            if (((WeakReference<LifeTimeMonitor>)state).TryGetTarget(out var monitor))
                monitor.Dispatch();
        }

        // All deadlines are monotonic. Only the earliest needs a wake-up.
        private void Schedule()
        {
            if (dispatching) return;
            int delay = Timeout.Infinite;
            if (MonitorList.Count > 0)
            {
                long remaining = (long)MonitorList.GetKey(0) - Stopwatch.GetTimestamp();
                delay = (int)Math.Min(int.MaxValue,
                    Math.Ceiling(Math.Max(0, remaining) * 1000.0 / Stopwatch.Frequency));
            }
            timer.Change(delay, Timeout.Infinite);
        }

        private void Dispatch()
        {
            lock (MonitorLock)
            {
                if (dispatching) return;
                dispatching = true;
            }
            try
            {
                while (true)
                {
                    object key;
                    lock (MonitorLock)
                    {
                        if (MonitorList.Count == 0 ||
                            (long)MonitorList.GetKey(0) > Stopwatch.GetTimestamp()) return;
                        key = MonitorList.GetByIndex(0);
                        MonitorList.RemoveAt(0);
                    }
                    // A callback may cancel or renew another due entry.
                    OnExpiredEvent.Fire(this, key);
                }
            }
            finally
            {
                lock (MonitorLock)
                {
                    dispatching = false;
                    Schedule();
                }
            }
        }

        public void Clear()
        {
            lock (MonitorLock)
            {
                MonitorList.Clear();
                Schedule();
            }
        }

        /// <summary>
        /// Remove the pending callback associated with this object.
        /// </summary>
        /// <param name="obj">Object associated with the pending callback</param>
        /// <returns></returns>
        public bool Remove(object obj)
        {
            if (obj == null)
                return false;
            lock (MonitorLock)
            {
                int index = MonitorList.IndexOfValue(obj);
                if (index < 0) return false;
                MonitorList.RemoveAt(index);
                if (index == 0) Schedule();
                return true;
            }
        }

        public void Add(object obj, int secondTimeout)
        {
            Add(obj, (double)secondTimeout);
        }

        /// <summary>
        /// Add a new callback event for a given object in a given number of
        /// seconds in the future. This class will call back at the appropriate
        /// time unless the event was removed, or was added with a new time.
        /// There can only be one pending event per object.
        /// </summary>
        /// <param name="obj">Object that will be returned to the user when the event is triggered</param>
        /// <param name="secondTimeout">Number of seconds to wait before calling the event</param>
        public void Add(object obj, double secondTimeout)
        {
            if (obj == null)
                return;
            if (double.IsNaN(secondTimeout) || secondTimeout > int.MaxValue)
                throw new ArgumentOutOfRangeException(nameof(secondTimeout));
            lock (MonitorLock)
            {
                int index = MonitorList.IndexOfValue(obj);
                if (index >= 0) MonitorList.RemoveAt(index);
                long deadline = Stopwatch.GetTimestamp() +
                    (long)Math.Ceiling(Math.Max(0.01, secondTimeout) * Stopwatch.Frequency);
                while (MonitorList.ContainsKey(deadline)) ++deadline;
                MonitorList.Add(deadline, obj);
                if (index == 0 || deadline == (long)MonitorList.GetKey(0)) Schedule();
            }
        }
    }
}
