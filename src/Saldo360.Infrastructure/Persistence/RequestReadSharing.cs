using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Saldo360.Application;

namespace Saldo360.Infrastructure.Persistence;

/// <summary>
/// Janela scoped e sequencial. Os leitores estáticos que só recebem o contexto de dados a encontram pelo contexto.
/// Cada leitura guarda o retrato do PostgreSQL (<c>pg_current_snapshot</c>) em que foi feita. Retratos iguais enxergam exatamente os mesmos dados; qualquer transação que grave e
/// termine muda o retrato. Assim um valor antigo nunca é combinado com uma leitura mais nova, nem dentro nem fora das transações de leitura consistente.
/// </summary>
internal sealed class RequestReadSharing : IRequestReadSharing
{
    private static readonly ConditionalWeakTable<Saldo360DbContext, RequestReadSharing> ByContext = new();
    private readonly Dictionary<object, (string? Snapshot, object? Value)> _cache = [];
    private int _depth, _database, _reused;

    public RequestReadSharing(Saldo360DbContext db) => ByContext.AddOrUpdate(db, this);

    public bool Enabled { get; set; } = true;
    public (int Database, int Reused) Reads => (_database, _reused);

    public IDisposable Begin()
    {
        _depth++;
        return new Window(this);
    }

    /// <summary>Lê uma vez por retrato do banco. <paramref name="key"/> identifica a leitura E todos os seus parâmetros; o resultado é compartilhado e não pode ser alterado por quem o recebe.</summary>
    internal static async Task<T> ReadAsync<T>(Saldo360DbContext db, object key, Func<Task<T>> load, CancellationToken ct)
    {
        if (!ByContext.TryGetValue(db, out var sharing) || !sharing.Active) return await load();
        // O retrato é lido ANTES da carga: uma gravação entre os dois só faz a próxima leitura voltar ao banco.
        var snapshot = (await db.Database.SqlQueryRaw<string>("SELECT pg_current_snapshot()::text AS \"Value\"").ToListAsync(ct))[0];
        return await sharing.GetAsync(key, snapshot, load);
    }

    /// <summary>Lê uma vez por janela, sem conferir gravações: só para o que não muda o conteúdo financeiro da resposta (a permissão já concedida no início da requisição).</summary>
    internal static Task<T> ReadOnceAsync<T>(Saldo360DbContext db, object key, Func<Task<T>> load) =>
        ByContext.TryGetValue(db, out var sharing) && sharing.Active ? sharing.GetAsync(key, null, load) : load();

    private bool Active => Enabled && _depth > 0;

    private async Task<T> GetAsync<T>(object key, string? snapshot, Func<Task<T>> load)
    {
        if (_cache.TryGetValue(key, out var entry) && entry.Snapshot == snapshot) { _reused++; return (T)entry.Value!; }
        var value = await load();
        _database++;
        _cache[key] = (snapshot, value);
        return value;
    }

    private void End()
    {
        if (--_depth == 0) _cache.Clear();
    }

    private sealed class Window(RequestReadSharing owner) : IDisposable
    {
        private bool _closed;
        public void Dispose() { if (_closed) return; _closed = true; owner.End(); }
    }
}
