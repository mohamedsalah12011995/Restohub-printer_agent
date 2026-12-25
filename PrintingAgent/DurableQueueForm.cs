using System;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace PrintingAgent
{
    /// <summary>
    /// Operator view of the local durable queue. Ambiguous jobs are never
    /// auto-reprinted; the operator explicitly marks printed or returns the
    /// job to the server with the saved lease. Corrupt queues fail closed.
    /// </summary>
    public class DurableQueueForm : Form
    {
        private readonly DurablePrintQueue _queue;
        private readonly DurablePrintCoordinator _coordinator;
        private readonly ListView _list = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true };
        private readonly TextBox _note = new TextBox { Dock = DockStyle.Fill };
        private readonly Label _health = new Label { Dock = DockStyle.Fill, AutoSize = true };

        public DurableQueueForm(DurablePrintQueue queue, DurablePrintCoordinator coordinator)
        {
            _queue = queue;
            _coordinator = coordinator;
            Text = "Durable print queue";
            Width = 980;
            Height = 560;
            _list.Columns.Add("Job", 230);
            _list.Columns.Add("Order", 70);
            _list.Columns.Add("State", 150);
            _list.Columns.Add("Printer", 80);
            _list.Columns.Add("Paper bytes", 110);
            _list.Columns.Add("Attempt", 230);
            _list.Columns.Add("Error / resolution", 300);

            var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true };
            buttons.Controls.Add(Button("Refresh", (s, e) => RefreshList()));
            buttons.Controls.Add(Button("Mark Ambiguous printed", async (s, e) => await ResolveAsync(true)));
            buttons.Controls.Add(Button("Return Ambiguous to server", async (s, e) => await ResolveAsync(false)));
            buttons.Controls.Add(Button("Retry Ambiguous (no paper printed)", async (s, e) => await RetryNoPaperAsync()));
            buttons.Controls.Add(Button("Restore queue backup", (s, e) => RestoreBackup()));
            buttons.Controls.Add(Button("Acknowledge corrupt queue", (s, e) => AcknowledgeCorrupt()));

            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 4, ColumnCount = 1 };
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.Controls.Add(_health, 0, 0);
            layout.Controls.Add(_list, 0, 1);
            layout.Controls.Add(new Label { Text = "Operator note (required for Ambiguous/corrupt actions):", AutoSize = true }, 0, 2);
            var bottom = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2, ColumnCount = 1 };
            bottom.Controls.Add(_note, 0, 0);
            bottom.Controls.Add(buttons, 0, 1);
            layout.Controls.Add(bottom, 0, 3);
            Controls.Add(layout);
            RefreshList();
        }

        private static Button Button(string text, EventHandler handler)
        {
            var button = new Button { Text = text, AutoSize = true };
            button.Click += handler;
            return button;
        }

        private void RefreshList()
        {
            _health.Text = _queue.IsCorrupt
                ? "QUEUE CORRUPT — claim/printing blocked. Quarantine: " + _queue.CorruptQuarantinePath
                : "Queue healthy. Ambiguous jobs require an explicit operator decision.";
            _list.Items.Clear();
            foreach (var job in _queue.Snapshot().OrderBy(j => j.Job.CreatedAtUtc))
            {
                var item = new ListViewItem(job.Job.Id.ToString());
                item.SubItems.Add(job.Job.OrderId.ToString());
                item.SubItems.Add(job.State);
                item.SubItems.Add(job.Job.PrinterId?.ToString() ?? "-");
                item.SubItems.Add(job.PaperBytesWritten ? "YES" : job.PaperMarkerWritten ? "marker only" : "no");
                item.SubItems.Add(job.Job.PrintAttemptId?.ToString() ?? "-");
                item.SubItems.Add(job.OperatorResolution ?? job.LastError ?? string.Empty);
                item.Tag = job.Job.Id;
                _list.Items.Add(item);
            }
        }

        private Guid? SelectedJobId() =>
            _list.SelectedItems.Count == 0 ? (Guid?)null : (Guid)_list.SelectedItems[0].Tag;

        private bool RequireNote()
        {
            if (!string.IsNullOrWhiteSpace(_note.Text)) return true;
            MessageBox.Show(this, "Enter an operator note first.");
            return false;
        }

        private async System.Threading.Tasks.Task ResolveAsync(bool printed)
        {
            var jobId = SelectedJobId();
            if (jobId == null || !RequireNote()) return;
            var action = printed ? "mark this Ambiguous job PRINTED" : "RETURN this Ambiguous job to the server for reissue";
            if (MessageBox.Show(this, "Confirm: " + action + "?", "Operator decision",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                    MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            var confirmDuplicateRisk = false;
            if (!printed)
            {
                var selected = _queue.Get(jobId.Value);
                if (selected != null && selected.PaperBytesWritten)
                {
                    if (MessageBox.Show(this,
                            "WARNING: Paper bytes = YES. Returning this job will reissue it and may print a DUPLICATE receipt. Confirm you checked the printer/paper and explicitly accept duplicate risk?",
                            "Duplicate print risk", MessageBoxButtons.YesNo,
                            MessageBoxIcon.Stop, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
                    confirmDuplicateRisk = true;
                }
            }
            try
            {
                var ok = printed
                    ? await _coordinator.ResolveAmbiguousAsPrintedAsync(jobId.Value, Environment.UserName, _note.Text, CancellationToken.None)
                    : await _coordinator.ReturnAmbiguousToServerAsync(jobId.Value, Environment.UserName, _note.Text, CancellationToken.None, confirmDuplicateRisk);
                MessageBox.Show(this, ok ? "Resolution recorded." :
                    (_coordinator.LastOperatorRefusalReason ?? "Selected job is not Ambiguous."));
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message); }
            RefreshList();
        }


        private async System.Threading.Tasks.Task RetryNoPaperAsync()
        {
            var jobId = SelectedJobId();
            if (jobId == null || !RequireNote()) return;
            var job = _queue.Snapshot().FirstOrDefault(j => j.Job.Id == jobId.Value);
            if (job == null || job.State != "Ambiguous" || job.PaperBytesWritten)
            { MessageBox.Show(this, "Retry is only for Ambiguous jobs with Paper bytes = no/marker only."); return; }
            if (MessageBox.Show(this,
                    "Confirm NO paper was printed for this job and retry the same attempt?",
                    "Operator decision", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                    MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            try
            {
                var ok = await _coordinator.RetryAmbiguousNoPaperAsync(
                    jobId.Value, Environment.UserName, _note.Text, CancellationToken.None);
                MessageBox.Show(this, ok ? "Retry recorded and reconciliation started." :
                    (_coordinator.LastOperatorRefusalReason ??
                     "Retry refused; job remains Ambiguous."));
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message); }
            RefreshList();
        }

        private void RestoreBackup()
        {
            if (!_queue.IsCorrupt) { MessageBox.Show(this, "Queue is not corrupt."); return; }
            if (MessageBox.Show(this,
                    "Restore the last-known-good backup? It may be older than the quarantined queue; verify Ambiguous jobs afterwards.",
                    "Restore queue backup", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                    MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            MessageBox.Show(this, _queue.RestoreBackup() ? "Backup restored." : "No valid backup could be restored.");
            RefreshList();
        }

        private void AcknowledgeCorrupt()
        {
            if (!_queue.IsCorrupt || !RequireNote()) return;
            if (MessageBox.Show(this,
                    "Start with an empty local queue only after checking server jobs manually. The quarantined file is retained. Continue?",
                    "Acknowledge corrupt queue", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                    MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            MessageBox.Show(this, _queue.AcknowledgeCorruptQueue(Environment.UserName, _note.Text, DateTime.UtcNow)
                ? "Corrupt queue acknowledged with audit record." : "Queue is not corrupt.");
            RefreshList();
        }
    }
}
