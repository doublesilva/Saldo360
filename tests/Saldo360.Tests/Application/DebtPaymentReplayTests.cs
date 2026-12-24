using System.Reflection;
using Saldo360.Application.Debts;
using Saldo360.Application.Transactions;
using Saldo360.Application.Workspaces;
using Saldo360.Domain.Debts;
using Saldo360.Domain.Workspaces;

namespace Saldo360.Tests.Application;

/// <summary>Dois pedidos idênticos ao mesmo tempo: o primeiro é gravado depois que o segundo procurou a operação e antes de ele somar o que já foi pago.</summary>
[Trait("Category", "CORE")]
[Trait("Area", "Debts")]
public sealed class DebtPaymentReplayTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 16, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid Workspace = Guid.NewGuid(), Debt = Guid.NewGuid(), Installment = Guid.NewGuid(), Account = Guid.NewGuid(), User = Guid.NewGuid();

    [Theory]
    [InlineData("op-1", true, DebtInstallmentAccess.Allowed)]    // o mesmo pedido devolve o pagamento já gravado
    [InlineData("op-1", false, DebtInstallmentAccess.Conflict)]  // mesma operação com outro conteúdo
    [InlineData("op-2", true, DebtInstallmentAccess.Invalid)]    // outro pagamento: a parcela já está paga
    public async Task APaymentRecordedMeanwhileIsRecognizedInsteadOfExceedingTheInstallment(string recordedOperation, bool samePayload, DebtInstallmentAccess expected)
    {
        var recorded = FinancialDebtPayment.Create(Workspace, Debt, Installment, Account, new(recordedOperation, new(2026, 10, 16), 100m, null, null, null, null), Guid.NewGuid(), Now);
        var dto = new PaymentDto(recorded.Id, Installment, Account, recorded.PaymentDate, 100m, null, null, recorded.BankTransactionId, recordedOperation, false, Now);
        var searches = 0;
        var repository = Stub.Of<IFinancialDebtInstallmentRepository>((method, args) => method switch
        {
            "GetDebtAsync" => Task.FromResult<FinancialDebt?>(FinancialDebt.Create(Workspace, Details(), Now)),
            "GetInstallmentAsync" => Task.FromResult<FinancialDebtInstallment?>(FinancialDebtInstallment.Create(Workspace, Debt, new(1, new(2026, 11, 10), 100m, null, null, null, null), Now)),
            "FindPaymentByOperationAsync" => Task.FromResult(searches++ > 0 && (string)args[1]! == recordedOperation ? recorded : null),
            "ListPaymentsAsync" => Task.FromResult<IReadOnlyList<PaymentDto>>([dto]),
            "PaymentPayloadMatchesAsync" => Task.FromResult(samePayload),
            "GetPaymentAsync" => Task.FromResult<PaymentDto?>(dto),
            _ => throw new InvalidOperationException($"{method} não era esperado: nada pode ser gravado.")
        });
        var service = new FinancialDebtInstallmentService(
            Stub.Of<IFinancialWorkspaceRepository>((_, _) => Task.FromResult<FinancialWorkspaceRole?>(FinancialWorkspaceRole.Owner)), repository,
            Stub.Of<IReferenceLookup>((_, _) => Task.FromResult<AccountState?>(new AccountState(true))), TimeProvider.System);

        var result = await service.PayAsync(Workspace, Debt, Installment, User, new("op-1", Account, new(2026, 10, 16), "100.00", null, null, null, null), CancellationToken.None);

        Assert.Equal(expected, result.Access);
        Assert.Equal(expected == DebtInstallmentAccess.Allowed ? recorded.Id : null, result.Payment?.Id);
    }

    private static DebtDetails Details() => new(Account, "Empréstimo", null, DebtType.PersonalLoan, null, 500m, null, null, null, new(2026, 1, 1), null, null, null, null, null, null, null);

    public class Stub : DispatchProxy
    {
        private Func<string, object?[], object?> _answer = (_, _) => null;

        public static T Of<T>(Func<string, object?[], object?> answer) where T : class
        {
            var proxy = Create<T, Stub>();
            ((Stub)(object)proxy)._answer = answer;
            return proxy;
        }

        protected override object? Invoke(MethodInfo? method, object?[]? args) => _answer(method!.Name, args ?? []);
    }
}
