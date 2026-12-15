namespace Saldo360.Application;

/// <summary>
/// Tempos de uma requisição (scoped), devolvidos no cabeçalho Server-Timing de quem o expõe. Guarda só nomes de etapa e milissegundos, nunca valores financeiros.
/// </summary>
public sealed class RequestTimings
{
    private readonly List<(string Name, double Milliseconds)> _entries = [];

    public IReadOnlyList<(string Name, double Milliseconds)> Entries => _entries;

    public void Add(string name, double milliseconds) => _entries.Add((name, milliseconds));

    public async Task<T> MeasureAsync<T>(string name, Func<Task<T>> work)
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        try { return await work(); }
        finally { Add(name, System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds); }
    }
}
