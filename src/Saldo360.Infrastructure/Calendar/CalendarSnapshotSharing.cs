using Saldo360.Application.Calendar;

namespace Saldo360.Infrastructure.Calendar;

/// <summary>Janela scoped e sequencial de retratos de saldos e do repasse PJ projetado, por recorte exato (workspace, conta, período, hoje).</summary>
internal sealed class CalendarSnapshotSharing : ICalendarSnapshotSharing
{
    private readonly Dictionary<(Guid Workspace, Guid? Account, DateOnly? From, DateOnly Through, DateOnly Today, bool AutoPlan), FinancialCalendarBalanceSnapshot?> _snapshots = [];
    private readonly Dictionary<(Guid Workspace, DateOnly Today, DateOnly Through), AutoTransferPlan?> _plans = [];
    private int _depth, _database, _reused;

    public bool Enabled { get; set; } = true;
    public (int Database, int Reused) Reads => (_database, _reused);
    private bool Open => Enabled && _depth > 0;

    public IDisposable Begin()
    {
        _depth++;
        return new Window(this);
    }

    public void Invalidate()
    {
        _snapshots.Clear();
        _plans.Clear();
    }

    internal async Task<FinancialCalendarBalanceSnapshot?> SnapshotAsync(
        (Guid, Guid?, DateOnly?, DateOnly, DateOnly, bool) key, Func<Task<FinancialCalendarBalanceSnapshot?>> load)
    {
        if (!Open) return await load();
        if (_snapshots.TryGetValue(key, out var shared)) { _reused++; return shared; }
        var snapshot = await load();
        _database++;
        _snapshots[key] = snapshot;
        return snapshot;
    }

    internal async Task<AutoTransferPlan?> PlanAsync((Guid, DateOnly, DateOnly) key, Func<Task<AutoTransferPlan?>> load)
    {
        if (!Open) return await load();
        if (_plans.TryGetValue(key, out var shared)) return shared;
        var plan = await load();
        _plans[key] = plan;
        return plan;
    }

    private void End()
    {
        if (--_depth == 0) Invalidate();
    }

    private sealed class Window(CalendarSnapshotSharing owner) : IDisposable
    {
        private bool _closed;
        public void Dispose() { if (_closed) return; _closed = true; owner.End(); }
    }
}
