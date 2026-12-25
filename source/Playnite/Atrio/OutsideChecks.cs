using Playnite.SDK;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Playnite.Atrio
{
    /// <summary>
    /// What lives outside Atrio and doesn't tell when it changes, such as whether the program of a store is
    /// installed. It is asked again in the background, each key on its own thread, so one that fails or takes long
    /// holds back neither the others nor the page. An answer never overwrites one that was asked for later.
    /// A few questions run at a time: more only fight each other and take the processor from the window.
    /// </summary>
    public sealed class OutsideChecks<TKey, TValue>
    {
        private sealed class Entry
        {
            public TKey Name;
            public TValue Value;
            public bool Known;
            public int Asked;
            public int Answered;
            public Task Running;
            public DateTime Since;
            public bool Failed;
        }

        private const int AtATime = 4;

        private static readonly ILogger logger = LogManager.GetLogger();
        private static readonly TimeSpan longestTurn = TimeSpan.FromSeconds(1);
        private readonly SemaphoreSlim turns = new SemaphoreSlim(AtATime);
        private readonly Dictionary<TKey, Entry> entries = new Dictionary<TKey, Entry>();
        private readonly TimeSpan patience;
        private readonly TValue failed;

        /// <param name="failed">The answer of a question that throws.</param>
        /// <param name="patience">A question still unanswered after this long is asked again beside it.</param>
        public OutsideChecks(TValue failed, TimeSpan? patience = null)
        {
            this.failed = failed;
            this.patience = patience ?? TimeSpan.FromSeconds(30);
        }

        /// <summary>The last answer, if there was one.</summary>
        public bool TryGet(TKey key, out TValue value)
        {
            lock (entries)
            {
                if (entries.TryGetValue(key, out var entry) && entry.Known)
                {
                    value = entry.Value;
                    return true;
                }
            }

            value = default(TValue);
            return false;
        }

        /// <summary>
        /// Asks again. The task ends when that answer is in. <paramref name="changed"/> runs, on the thread that got
        /// the answer, only when it differs from what was known.
        /// </summary>
        public Task Ask(TKey key, Func<TValue> ask, Action changed = null)
        {
            Task question;
            lock (entries)
            {
                if (!entries.TryGetValue(key, out var entry))
                {
                    entry = new Entry { Name = key };
                    entries.Add(key, entry);
                }

                if (entry.Running != null && !entry.Running.IsCompleted && DateTime.UtcNow - entry.Since < patience)
                {
                    return entry.Running;
                }

                var number = ++entry.Asked;
                entry.Since = DateTime.UtcNow;
                question = new Task(() => InTurn(entry, number, ask, changed), TaskCreationOptions.LongRunning);
                entry.Running = question;
            }

            // Outside the lock: starting a thread takes long on a busy computer, and whoever reads an answer
            // meanwhile, the window among them, mustn't wait for it.
            question.Start(TaskScheduler.Default);
            return question;
        }

        private void InTurn(Entry entry, int number, Func<TValue> ask, Action changed)
        {
            // The thread is this question's own, so its priority goes with it.
            Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;

            // With every turn taken by slow ones, the next doesn't wait for them any longer.
            var taken = turns.Wait(longestTurn);
            try
            {
                Answer(entry, number, ask, changed);
            }
            finally
            {
                if (taken)
                {
                    turns.Release();
                }
            }
        }

        private void Answer(Entry entry, int number, Func<TValue> ask, Action changed)
        {
            TValue value;
            try
            {
                value = ask();
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                // Told once: it is asked on every opening.
                if (entry.Failed)
                {
                    logger.Debug(e, "Failed to look at something outside Atrio.");
                }
                else
                {
                    entry.Failed = true;
                    logger.Warn(e, $"Failed to look at something outside Atrio: {entry.Name}.");
                }

                value = failed;
            }

            lock (entries)
            {
                if (number < entry.Answered)
                {
                    return;
                }

                entry.Answered = number;
                if (entry.Known && EqualityComparer<TValue>.Default.Equals(entry.Value, value))
                {
                    return;
                }

                entry.Value = value;
                entry.Known = true;
            }

            changed?.Invoke();
        }
    }
}
