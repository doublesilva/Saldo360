using System.Globalization;
using Saldo360.Application.Workspaces;
using Saldo360.Domain.Common;
using Saldo360.Domain.Goals;

namespace Saldo360.Application.Goals;

public sealed class FinancialGoalService(IFinancialWorkspaceRepository workspaces, IFinancialGoalRepository repository, ReserveTargetService reserve, TimeProvider time)
{
    public async Task<FinancialGoalResult> CreateAsync(Guid workspaceId, Guid userId, FinancialGoalInput input, CancellationToken ct)
    { if (!await Member(workspaceId,userId,ct)) return new(FinancialGoalAccess.NotFound,null,null); var (d,e)=await ValidateAsync(workspaceId,userId,input,null,ct); if(d is null)return new(FinancialGoalAccess.Invalid,null,e); var g=FinancialGoal.Create(workspaceId,d,time.GetUtcNow()); await repository.AddAsync(g,ct); return new(FinancialGoalAccess.Allowed,await GetAsync(workspaceId,g.Id,userId,ct),null); }
    public async Task<FinancialGoalDto?> GetAsync(Guid workspaceId,Guid id,Guid userId,CancellationToken ct)=>await Member(workspaceId,userId,ct)&&await repository.GetAsync(workspaceId,id,ct) is{ } goal?await ResolvedAsync(goal,userId,ct):null;
    public async Task<(IReadOnlyList<FinancialGoalDto>? Items,bool NotFound)> ListAsync(Guid workspaceId,Guid userId,bool includeArchived,CancellationToken ct)=>!await Member(workspaceId,userId,ct)?(null,true):(await ResolvedAsync(await repository.ListAsync(workspaceId,includeArchived,ct),userId,ct),false);
    public async Task<FinancialGoalResult> UpdateAsync(Guid workspaceId,Guid id,Guid userId,FinancialGoalInput input,CancellationToken ct){if(!await Member(workspaceId,userId,ct))return new(FinancialGoalAccess.NotFound,null,null);var g=await repository.FindAsync(workspaceId,id,ct);if(g is null)return new(FinancialGoalAccess.NotFound,null,null);var(d,e)=await ValidateAsync(workspaceId,userId,input,g,ct);if(d is null)return new(FinancialGoalAccess.Invalid,null,e);try{g.Update(d,time.GetUtcNow());await repository.SaveAsync(ct);return new(FinancialGoalAccess.Allowed,await GetAsync(workspaceId,id,userId,ct),null);}catch(InvalidOperationException ex){return new(FinancialGoalAccess.Conflict,null,null,ex.Message);}}
    public async Task<FinancialGoalResult> ChangeAsync(Guid workspaceId,Guid id,Guid userId,string op,CancellationToken ct){if(!await Member(workspaceId,userId,ct))return new(FinancialGoalAccess.NotFound,null,null);var g=await repository.FindAsync(workspaceId,id,ct);if(g is null)return new(FinancialGoalAccess.NotFound,null,null);try{var n=time.GetUtcNow();if(op is not("pause" or "resume"))g.SettleTarget((await reserve.ResolveAsync(workspaceId,userId,g.TargetMonths,g.TargetAmount,g.Status,ct)).Amount);if(op=="pause")g.Pause(n);else if(op=="resume")g.Resume(n);else if(op=="complete")g.Complete(n);else g.Archive(n);await repository.SaveAsync(ct);return new(FinancialGoalAccess.Allowed,await GetAsync(workspaceId,id,userId,ct),null);}catch(InvalidOperationException ex){return new(FinancialGoalAccess.Conflict,null,null,ex.Message);}}
    public async Task<Saldo360.Application.Dashboard.Overview.OverviewEssentialsDto?> ReserveBaseAsync(Guid workspaceId, Guid userId, CancellationToken ct) =>
        await Member(workspaceId, userId, ct) ? await reserve.BaseAsync(workspaceId, userId, ct) : null;

    private async Task<FinancialGoalDto> ResolvedAsync(FinancialGoalDto goal, Guid userId, CancellationToken ct)
    {
        var target = await reserve.ResolveAsync(goal.WorkspaceId, userId, goal.TargetMonths, goal.TargetAmount, goal.Status, ct);
        return goal with { TargetAmount = target.Amount, TargetBasis = target.Basis, TargetBasisReason = target.Reason };
    }

    private async Task<IReadOnlyList<FinancialGoalDto>> ResolvedAsync(IReadOnlyList<FinancialGoalDto> items, Guid userId, CancellationToken ct)
    {
        var resolved = new List<FinancialGoalDto>(items.Count);
        foreach (var goal in items) resolved.Add(await ResolvedAsync(goal, userId, ct));
        return resolved;
    }

    /// <summary>Meta em meses: o valor sai da média essencial. Sem a média, só passa a edição que mantém os meses já salvos (vale o último valor); criar ou mudar os meses exige a base.</summary>
    private async Task<(FinancialGoalDetails?, Dictionary<string, string[]>)> ValidateAsync(Guid workspaceId, Guid userId, FinancialGoalInput input, FinancialGoal? current, CancellationToken ct)
    {
        if (input.TargetMonths is not { } months) return Validate(input);
        // O valor digitado não participa: "1.00" só satisfaz a validação comum dos demais campos.
        var (details, errors) = Validate(input with { TargetAmount = "1.00" });
        if (!string.IsNullOrWhiteSpace(input.TargetAmount)) errors["targetAmount"] = ["Informe a meta em meses ou em valor, não nos dois."];
        if (months is < 1 or > FinancialGoal.MaxTargetMonths) errors["targetMonths"] = [$"Informe de 1 a {FinancialGoal.MaxTargetMonths} meses."];
        else if (details is not null && details.GoalType != FinancialGoalType.EmergencyFund) errors["targetMonths"] = ["Só a reserva de emergência pode ter a meta em meses."];
        if (details is null || errors.Count > 0) return (null, errors);

        var basis = await reserve.BaseAsync(workspaceId, userId, ct);
        var amount = ReserveTargetService.Amount(basis, months) ?? (current?.TargetMonths == months ? current.TargetAmount : null);
        if (amount is not { } target) errors["targetMonths"] = ["Ainda não há média de despesas essenciais. Marque as categorias essenciais ou informe a meta em valor."];
        else if (Money.Validate(target, "O valor") is { } invalid) errors["targetMonths"] = [invalid];
        else return (details with { TargetAmount = target, TargetMonths = months }, errors);
        return (null, errors);
    }

    private static (FinancialGoalDetails?,Dictionary<string,string[]>) Validate(FinancialGoalInput i){var e=new Dictionary<string,string[]>();var n=i.Name?.Trim()??string.Empty;if(n.Length==0)e["name"]=["Informe o nome do objetivo."];else if(n.Length>FinancialGoal.NameMaxLength)e["name"]=["O nome do objetivo excede o limite."];var d=string.IsNullOrWhiteSpace(i.Description)?null:i.Description.Trim();if(d is{Length:>FinancialGoal.DescriptionMaxLength})e["description"]=["A descrição excede o limite."];if(!Enum.TryParse<FinancialGoalType>(i.GoalType,true,out var type))e["goalType"]=["Tipo de objetivo inválido."];if(!Enum.TryParse<FinancialGoalPriority>(i.Priority,true,out var priority))e["priority"]=["Prioridade inválida."];decimal amount=0;if(string.IsNullOrWhiteSpace(i.TargetAmount)||!decimal.TryParse(i.TargetAmount,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out amount)||amount<=0||Money.Validate(amount,"O valor") is not null)e["targetAmount"]=["Informe um valor positivo com até duas casas."];if(e.Count>0)return(null,e);return(new FinancialGoalDetails(n,d,type,amount,i.TargetDate,priority),e);}
    private async Task<bool> Member(Guid workspaceId,Guid userId,CancellationToken ct)=>await workspaces.GetOwnerRoleAsync(workspaceId,userId,ct) is not null;
}
