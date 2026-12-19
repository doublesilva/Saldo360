namespace Saldo360.Application;

/// <summary>
/// Executa uma montagem longa (vários serviços e repositórios) sobre um ÚNICO instante do banco e lê cada dado repetido uma vez só.
/// Como tudo vem do mesmo instante, um pagamento gravado no meio da montagem não aparece pago em um bloco e pendente em outro: ele entra na próxima leitura.
/// Só para leituras: qualquer gravação dentro da montagem falha.
/// </summary>
public interface IConsistentReads
{
    /// <summary>Falso = caminho original (cada bloco lê o seu instante, sem reaproveitar). Existe para comparar os dois caminhos e para desligar o recurso.</summary>
    bool Enabled { get; set; }
    Task<T> RunAsync<T>(Func<Task<T>> read, CancellationToken cancellationToken);
}
