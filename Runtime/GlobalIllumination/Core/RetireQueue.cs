using System;
using System.Collections.Generic;

namespace InfinityTech.Rendering.GlobalIllumination
{
    /// <summary>
    /// Items freed by a published change that the GPU may still read: they collect in the open batch, a batch closes once per
    /// frame with a ticket, and the owner takes it back (<see cref="Take"/>, then <see cref="Recycle"/>) once the reuse fence
    /// of that frame has passed. The caller owns the fence; batch lists are reused.
    /// </summary>
    public sealed class RetireQueue<T>
    {
        private readonly List<T> m_Open = new List<T>();
        private readonly Dictionary<int, List<T>> m_Closed = new Dictionary<int, List<T>>();
        private readonly Stack<List<T>> m_Free = new Stack<List<T>>();
        private int m_NextTicket;

        public void Add(T item) => m_Open.Add(item);

        public void AddRange(List<T> items) => m_Open.AddRange(items);

        public int Close()
        {
            int ticket = m_NextTicket++;
            List<T> batch = m_Free.Count > 0 ? m_Free.Pop() : new List<T>(m_Open.Count);
            batch.AddRange(m_Open);
            m_Closed.Add(ticket, batch);
            m_Open.Clear();
            return ticket;
        }

        public List<T> Take(int ticket)
        {
            if (!m_Closed.Remove(ticket, out List<T> batch))
            {
                throw new InvalidOperationException($"Retire batch {ticket} is not closed or was already taken.");
            }
            return batch;
        }

        public void Recycle(List<T> batch)
        {
            batch.Clear();
            m_Free.Push(batch);
        }
    }
}
