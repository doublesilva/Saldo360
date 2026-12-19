namespace Saldo360.Application;

/// <summary>
/// Reaproveita, dentro de uma janela explícita da requisição, leituras que vários blocos da mesma tela repetem com os mesmos parâmetros (obrigações fixas, camadas do orçamento,
/// conciliação de saldo). Uma leitura só é reaproveitada se o banco confirmar que nada foi gravado desde que ela foi feita; havendo gravação, ela volta ao banco.
/// Fora da janela, ou com <see cref="Enabled"/> falso, cada chamada lê do banco como sempre. Só para leituras; execução sequencial.
/// </summary>
public interface IRequestReadSharing
{
    /// <summary>Falso = caminho original (uma leitura por chamada). Existe para comparar os dois caminhos e para desligar o reaproveitamento.</summary>
    bool Enabled { get; set; }
    /// <summary>Abre a janela (pode ser aninhada); ao fechar a mais externa, o conteúdo é descartado.</summary>
    IDisposable Begin();
    /// <summary>Leituras que foram ao banco e leituras atendidas pela janela, desde a criação do escopo (diagnóstico e testes).</summary>
    (int Database, int Reused) Reads { get; }
}
