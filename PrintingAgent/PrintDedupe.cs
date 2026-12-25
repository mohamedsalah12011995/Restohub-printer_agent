using System;
using System.Collections.Generic;

namespace PrintingAgent
{
    public sealed class PrintDedupe
    {
        private readonly object _gate = new object();
        private readonly Dictionary<int, DateTimeOffset> _seen = new Dictionary<int, DateTimeOffset>();
        private readonly TimeSpan _window;

        public PrintDedupe(TimeSpan window)
        {
            _window = window;
        }

        public bool TryAccept(int orderId, DateTimeOffset now)
        {
            lock (_gate)
            {
                var expired = new List<int>();
                foreach (var pair in _seen)
                {
                    if (now - pair.Value >= _window)
                        expired.Add(pair.Key);
                }
                foreach (var id in expired)
                    _seen.Remove(id);

                if (_seen.ContainsKey(orderId))
                    return false;

                _seen[orderId] = now;
                return true;
            }
        }
    }
}
