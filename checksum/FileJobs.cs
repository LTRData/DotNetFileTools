using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace checksum;

internal static class FileJobs
{
    internal static bool IsMono { get; } = Type.GetType("Mono.Runtime") is not null;

    internal static void Run<T>(IEnumerable<T> items, int jobs, Action<T, FileHasher> process)
    {
        if (jobs == 1)
        {
            var hasher = new FileHasher();
            foreach (var item in items)
            {
                process(item, hasher);
            }

            return;
        }

        using var enumerator = items.GetEnumerator();
        var inputLock = new object();
        var finished = false;

        if (IsMono)
        {
            RunJoinedWorkers(jobs, RunWorker);
        }
        else
        {
            _ = Parallel.For(0, jobs, new ParallelOptions { MaxDegreeOfParallelism = jobs },
                (_, state) =>
                {
                    RunWorker(() => state.ShouldExitCurrentIteration);
                    state.Stop();
                });
        }

        void RunWorker(Func<bool> shouldStop)
        {
            var hasher = new FileHasher();
            while (true)
            {
                T item;
                lock (inputLock)
                {
                    if (finished || shouldStop())
                    {
                        return;
                    }

                    try
                    {
                        if (!enumerator.MoveNext())
                        {
                            finished = true;
                            return;
                        }

                        item = enumerator.Current;
                    }
                    catch
                    {
                        finished = true;
                        throw;
                    }
                }

                process(item, hasher);
            }
        }
    }

    private static void RunJoinedWorkers(int jobs, Action<Func<bool>> runWorker)
    {
        // Mono can hang or emit diagnostics at process shutdown after using its thread pool.
        // Bound and join our own workers. The caller itself occupies one slot.
        var workers = new Thread[Math.Min(jobs, Math.Max(1, Environment.ProcessorCount)) - 1];
        var failures = new List<Exception>();
        var stopping = 0;
        var started = 0;
        try
        {
            for (; started < workers.Length; started++)
            {
                var thread = new Thread(Run);
                thread.Start();
                workers[started] = thread;
            }

            Run();
        }
        finally
        {
            _ = Interlocked.Exchange(ref stopping, 1);
            for (var index = 0; index < started; index++)
            {
                workers[index].Join();
            }
        }

        if (failures.Count != 0)
        {
            throw new AggregateException(failures);
        }

        void Run()
        {
            try
            {
                runWorker(() => Interlocked.CompareExchange(ref stopping, 0, 0) != 0);
            }
            catch (Exception ex)
            {
                _ = Interlocked.Exchange(ref stopping, 1);
                lock (failures)
                {
                    failures.Add(ex);
                }
            }
        }
    }
}