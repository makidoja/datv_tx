using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace DatvTx.Core
{
    /// <summary>Runs clean-up steps side by side with an overall time limit, so one radio or broker that doesn't
    /// answer can't keep the window hanging on exit.</summary>
    public static class Shutdown
    {
        public static void RunAll(TimeSpan limit, params Action[] steps)
        {
            var tasks = new List<Task>();
            foreach (var step in steps)
            {
                if (step == null) continue;
                var s = step;
                tasks.Add(Task.Run(() => { try { s(); } catch { } }));
            }
            try { Task.WaitAll(tasks.ToArray(), limit); } catch { }
        }
    }
}
