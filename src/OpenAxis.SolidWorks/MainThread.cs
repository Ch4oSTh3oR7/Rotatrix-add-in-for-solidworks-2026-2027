using System;
using System.Windows.Forms;

namespace OpenAxis.SolidWorks
{
    /// <summary>
    /// Marshals work onto the SOLIDWORKS main (STA/UI) thread. The SOLIDWORKS API is not
    /// thread-safe and must only be called from the thread that loaded the add-in, but OpenAxis
    /// messages arrive on a background WebSocket thread. Constructed during
    /// <c>ConnectToSW</c> (which runs on the main thread) so the hidden control's handle is
    /// owned by the right thread; <see cref="Post"/> then hops any callback back onto it.
    /// </summary>
    internal sealed class MainThread : IDisposable
    {
        private readonly Control _marshaller;

        public MainThread()
        {
            _marshaller = new Control();
            // Force handle creation on the current (main) thread.
            var _ = _marshaller.Handle;
        }

        /// <summary>Queues <paramref name="action"/> to run on the main thread. Non-blocking.</summary>
        public void Post(Action action)
        {
            if (action == null) return;
            try
            {
                if (_marshaller.IsDisposed) return;
                _marshaller.BeginInvoke(action);
            }
            catch (Exception)
            {
                // Handle destroyed during shutdown; drop the callback.
            }
        }

        public void Dispose()
        {
            try { if (!_marshaller.IsDisposed) _marshaller.Dispose(); } catch { }
        }
    }
}
