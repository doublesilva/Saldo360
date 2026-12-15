namespace Saldo360.Application.Calendar;

/// <summary>
/// Compartilha, dentro de uma janela explícita da requisição, os retratos de saldos da Agenda (<see cref="IFinancialCalendarBalanceRepository"/>) e o repasse PJ projetado
/// que cada retrato lê. A Visão Geral lê o mesmo retrato (mesma conta, período e data) em vários blocos; com a janela, cada recorte vai ao banco uma vez só.
/// Fora da janela, ou com <see cref="Enabled"/> falso, cada leitura vai ao banco como sempre. Execução sequencial; nada é gravado.
/// </summary>
public interface ICalendarSnapshotSharing
{
    /// <summary>Falso = caminho original (uma leitura por chamada). Existe para comparar os dois caminhos e para desligar o reaproveitamento.</summary>
    bool Enabled { get; set; }
    /// <summary>Abre a janela (pode ser aninhada); ao fechar a mais externa, o conteúdo é descartado.</summary>
    IDisposable Begin();
    /// <summary>Descarta o conteúdo: a próxima leitura volta ao banco (por exemplo, quando o retrato da requisição mudou e o cálculo será refeito).</summary>
    void Invalidate();
    /// <summary>Retratos que foram ao banco e retratos atendidos pela janela, desde a criação do escopo (diagnóstico e testes).</summary>
    (int Database, int Reused) Reads { get; }
}
