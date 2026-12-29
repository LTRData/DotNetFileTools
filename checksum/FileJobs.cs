using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace checksum;

internal static class FileJobs
{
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
        _ = Parallel.For(0, jobs, new ParallelOptions { MaxDegreeOfParallelism = jobs }, (_, state) =>
        {
            var hasher = new FileHasher();
            while (true)
            {
                T item;
                lock (inputLock)
                {
                    if (state.ShouldExitCurrentIteration || !enumerator.MoveNext())
                    {
                        state.Stop();
                        return;
                    }

                    item = enumerator.Current;
                }

                process(item, hasher);
            }
        });
    }
}