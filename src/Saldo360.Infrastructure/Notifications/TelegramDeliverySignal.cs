namespace Saldo360.Infrastructure.Notifications;

/// <summary>Acorda a fila quando a pessoa pede um envio imediato. Perder o aviso só atrasa: a entrega está gravada e sai na próxima volta.</summary>
internal sealed class TelegramDeliverySignal : IDisposable
{
    private readonly SemaphoreSlim pending = new(0);

    public void Wake() => pending.Release();

    public async Task WaitAsync(TimeSpan interval, CancellationToken ct)
    {
        if (!await pending.WaitAsync(interval, ct)) return;
        while (pending.Wait(0, CancellationToken.None)) { } // vários pedidos, uma volta
    }

    public void Dispose() => pending.Dispose();
}
