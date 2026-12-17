using Saldo360.Domain.Categories;
using Saldo360.Domain.Transactions;

namespace Saldo360.Infrastructure.Transactions;

/// <summary>
/// Regra ÚNICA de como um lançamento entra nos indicadores de receita e despesa (Agenda, Visão Geral, evolução, planejamento). O saldo continua somando
/// todas as entradas e saídas de caixa; os indicadores separam o que é receita do que é devolução:
/// <list type="bullet">
/// <item><see cref="Row.Revenue"/> = receita de verdade: entrada que NÃO é devolução bancária confirmada;</item>
/// <item><see cref="Row.NetExpense"/> = despesa menos devoluções: uma devolução reduz a despesa na data do crédito (nunca vira receita);</item>
/// <item><see cref="Row.Refund"/> = valor devolvido no lançamento (informativo);</item>
/// <item><see cref="Row.NonRevenue"/> = entrada classificada numa categoria que não é receita (resgate, crédito do cartão para Pix): entra no caixa como
/// uma transferência recebida, nunca como receita nem como abatimento de despesa.</item>
/// </list>
/// Como Revenue + NonRevenue − NetExpense = Entradas − Saídas, a identidade do saldo se mantém em qualquer recorte.
/// </summary>
internal static class FinancialTransactionKpi
{
    internal sealed class Row
    {
        public Guid TransactionId { get; init; }
        public Guid AccountId { get; init; }
        public DateOnly Date { get; init; }
        public decimal Revenue { get; init; }
        public decimal NetExpense { get; init; }
        public decimal Refund { get; init; }
        public decimal CardPayment { get; init; }
        public decimal NonRevenue { get; init; }
    }

    /// <summary>Categorias cujo lançamento de entrada não é receita: as marcadas e as subcategorias de uma principal marcada.</summary>
    public static IQueryable<Guid?> NonRevenueCategoryIds(IQueryable<FinancialCategory> categories) =>
        categories.Where(c => c.ExcludedFromRevenue || categories.Any(p => p.Id == c.ParentCategoryId && p.ExcludedFromRevenue)).Select(c => (Guid?)c.Id);

    /// <param name="categories">As categorias do banco (para saber se a categoria do lançamento, ou a principal dela, está fora das receitas).</param>
    public static IQueryable<Row> Project(IQueryable<FinancialTransaction> transactions, IQueryable<FinancialCategory> categories) =>
        from t in transactions
        join c in categories on t.CategoryId equals (Guid?)c.Id into byCategory
        from category in byCategory.DefaultIfEmpty()
        join p in categories on category.ParentCategoryId equals (Guid?)p.Id into byParent
        from parent in byParent.DefaultIfEmpty()
        let nonRevenue = t.Type == CategoryType.Income && t.Origin != FinancialTransactionOrigin.PluggyRefund
            && ((category != null && category.ExcludedFromRevenue) || (parent != null && parent.ExcludedFromRevenue))
        select new Row
        {
            TransactionId = t.Id,
            AccountId = t.AccountId,
            Date = t.TransactionDate,
            Revenue = t.Type == CategoryType.Income && t.Origin != FinancialTransactionOrigin.PluggyRefund && !nonRevenue ? t.Amount : 0m,
            NetExpense = t.Type == CategoryType.Expense ? t.Amount : t.Origin == FinancialTransactionOrigin.PluggyRefund ? -t.Amount : 0m,
            Refund = t.Origin == FinancialTransactionOrigin.PluggyRefund ? t.Amount : 0m,
            CardPayment = t.Origin == FinancialTransactionOrigin.CreditCardInvoicePayment ? t.Amount : 0m,
            NonRevenue = nonRevenue ? t.Amount : 0m,
        };
}
