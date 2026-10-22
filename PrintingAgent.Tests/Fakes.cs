using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using PrintingAgent.Models;
using PrintingAgent.Printing;

namespace PrintingAgent.Tests
{
    internal sealed class FakePrintExecutor : IPrintExecutor
    {
        public bool Succeed { get; set; } = true;

        public Exception Throw { get; set; }

        public Queue<bool> Results { get; } = new Queue<bool>();

        public List<PrintRecord> Calls { get; } = new List<PrintRecord>();

        public List<byte[]> Logos { get; } = new List<byte[]>();

        public Task<bool> PrintAsync(
            PrintRecord job,
            byte[] logoBytes,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls.Add(job);
            Logos.Add(logoBytes);

            if (Throw != null)
                throw Throw;

            if (Results.Count > 0)
                return Task.FromResult(Results.Dequeue());

            return Task.FromResult(Succeed);
        }
    }

    internal sealed class FakeStatusClient : IPrintStatusClient
    {
        public bool Succeed { get; set; } = true;

        public Exception Throw { get; set; }

        public Func<OrderRDLC, bool> Responder { get; set; }

        public int Calls { get; private set; }

        public Task<bool> SetPrintedAsync(
            OrderRDLC printData,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls++;

            if (Throw != null)
                throw Throw;

            return Task.FromResult(Responder == null ? Succeed : Responder(printData));
        }
    }

    internal sealed class FakeObserver : IPrintJobObserver
    {
        public int Succeeded { get; private set; }

        public int Failed { get; private set; }

        public int Ambiguous { get; private set; }

        public bool LastFailureWasFinal { get; private set; }

        public Task OnPrintSucceededAsync(
            PersistedPrintJob job,
            PersistedPrintRecord record,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Succeeded++;
            return Task.CompletedTask;
        }

        public void OnPrintFailed(
            PersistedPrintJob job,
            PersistedPrintRecord record,
            string error,
            bool finalAttempt)
        {
            Failed++;
            LastFailureWasFinal = finalAttempt;
        }

        public void OnPrintAmbiguous(
            PersistedPrintJob job,
            PersistedPrintRecord record,
            string error)
        {
            Ambiguous++;
        }
    }
}
