using System;
using System.Threading.Tasks;

namespace PrintingAgent
{
    public static class WorkerRunner
    {
        public static Task RunBothAsync(Func<Task> first, Func<Task> second)
        {
            if (first == null) throw new ArgumentNullException(nameof(first));
            if (second == null) throw new ArgumentNullException(nameof(second));

            var firstTask = first();
            var secondTask = second();
            return Task.WhenAll(firstTask, secondTask);
        }
    }
}
