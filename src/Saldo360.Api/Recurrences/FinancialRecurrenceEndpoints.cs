using System.Text.Json.Serialization;
using Saldo360.Api.Authentication;
using Saldo360.Application.Recurrences;
using Saldo360.Domain.Common;

namespace Saldo360.Api.Recurrences;

public static class FinancialRecurrenceEndpoints
{
    public static IEndpointRouteBuilder MapFinancialRecurrenceEndpoints(this IEndpointRouteBuilder app)
    {
        var g=app.MapGroup("/api/financial-workspaces/{workspaceId:guid}/recurrences").RequireAuthorization();
        g.MapGet("/",List); g.MapPost("/",Create).AddEndpointFilter<ValidateCsrfTokenFilter>(); g.MapGet("/{id:guid}",Get); g.MapPut("/{id:guid}",Update).AddEndpointFilter<ValidateCsrfTokenFilter>();
        g.MapPost("/{id:guid}/pause",(Guid workspaceId,Guid id,CurrentUser u,FinancialRecurrenceService s,CancellationToken ct)=>Change(workspaceId,id,u,s,"pause",ct)).AddEndpointFilter<ValidateCsrfTokenFilter>();
        g.MapPost("/{id:guid}/resume",(Guid workspaceId,Guid id,CurrentUser u,FinancialRecurrenceService s,CancellationToken ct)=>Change(workspaceId,id,u,s,"resume",ct)).AddEndpointFilter<ValidateCsrfTokenFilter>();
        g.MapPost("/{id:guid}/end",(Guid workspaceId,Guid id,CurrentUser u,FinancialRecurrenceService s,CancellationToken ct)=>Change(workspaceId,id,u,s,"end",ct)).AddEndpointFilter<ValidateCsrfTokenFilter>();
        g.MapDelete("/{id:guid}", (Guid workspaceId,Guid id,CurrentUser u,FinancialRecurrenceService s,CancellationToken ct)=>Change(workspaceId,id,u,s,"archive",ct)).AddEndpointFilter<ValidateCsrfTokenFilter>();
        g.MapGet("/summary",Summary);
        g.MapGet("/{id:guid}/occurrences",Occurrences);
        g.MapPost("/{id:guid}/materialize",Materialize).AddEndpointFilter<ValidateCsrfTokenFilter>();
        g.MapGet("/{id:guid}/materializations",Materializations);
        g.MapPut("/{id:guid}/competences/{competence}/confirmed-amount",ConfirmCompetenceAmount).AddEndpointFilter<ValidateCsrfTokenFilter>();
        g.MapPost("/{id:guid}/competences/{competence}/bank-link",LinkBankTransaction).AddEndpointFilter<ValidateCsrfTokenFilter>();
        g.MapGet("/{id:guid}/competences/{competence}/bank-candidates",BankCandidates);
        // Competência fechada "a revisar": o usuário escolhe a movimentação que a pagou (e pode desfazer).
        g.MapGet("/{id:guid}/competences/{competence}/review-candidates",ReviewCandidates);
        g.MapPost("/{id:guid}/competences/{competence}/settle",SettleReview).AddEndpointFilter<ValidateCsrfTokenFilter>();
        g.MapPost("/{id:guid}/competences/{competence}/unsettle",UnsettleReview).AddEndpointFilter<ValidateCsrfTokenFilter>();
        return app;
    }
    private static async Task<IResult> Create(Guid workspaceId,RecurrenceRequest? request,CurrentUser user,FinancialRecurrenceService service,CancellationToken ct){if(await user.GetUserIdAsync(ct) is not{ } uid)return Results.Unauthorized();var r=await service.CreateAsync(workspaceId,uid,ToInput(request),ct);return Result(r,x=>Results.Created($"/api/financial-workspaces/{workspaceId}/recurrences/{x.Id}",RecurrenceResponse.From(x)));}
    private static async Task<IResult> Get(Guid workspaceId,Guid id,CurrentUser user,FinancialRecurrenceService service,CancellationToken ct){if(await user.GetUserIdAsync(ct) is not{ } uid)return Results.Unauthorized();var r=await service.GetAsync(workspaceId,id,uid,ct);return r is null?Results.NotFound():Results.Ok(RecurrenceResponse.From(r));}
    private static async Task<IResult> Summary(Guid workspaceId,CurrentUser user,FinancialRecurrenceService service,CancellationToken ct){if(await user.GetUserIdAsync(ct) is not{ } uid)return Results.Unauthorized();var r=await service.SummaryAsync(workspaceId,uid,ct);return r is null?Results.NotFound():Results.Ok(RecurrenceSummaryResponse.From(r));}
    private static async Task<IResult> List(Guid workspaceId,bool? includeArchived,CurrentUser user,FinancialRecurrenceService service,CancellationToken ct){if(await user.GetUserIdAsync(ct) is not{ } uid)return Results.Unauthorized();var r=await service.ListAsync(workspaceId,uid,includeArchived??false,ct);return r.NotFound?Results.NotFound():Results.Ok(r.Items!.Select(RecurrenceResponse.From));}
    private static async Task<IResult> Update(Guid workspaceId,Guid id,RecurrenceRequest? request,CurrentUser user,FinancialRecurrenceService service,CancellationToken ct){if(await user.GetUserIdAsync(ct) is not{ } uid)return Results.Unauthorized();return Result(await service.UpdateAsync(workspaceId,id,uid,ToInput(request),ct),x=>Results.Ok(RecurrenceResponse.From(x)));}
    private static async Task<IResult> Change(Guid workspaceId,Guid id,CurrentUser user,FinancialRecurrenceService service,string operation,CancellationToken ct){if(await user.GetUserIdAsync(ct) is not{ } uid)return Results.Unauthorized();return Result(await service.ChangeAsync(workspaceId,id,uid,operation,ct),x=>Results.Ok(RecurrenceResponse.From(x)));}
    private static async Task<IResult> Occurrences(Guid workspaceId,Guid id,string? from,string? through,CurrentUser user,FinancialRecurrenceService service,CancellationToken ct){if(await user.GetUserIdAsync(ct) is not{ } uid)return Results.Unauthorized();var errors=new Dictionary<string,string[]>();var f=IsoDateQuery.Parse(from,"from",errors);var t=IsoDateQuery.Parse(through,"through",errors);if(f is null)errors["from"]=["Informe a data inicial no formato yyyy-MM-dd."];if(t is null)errors["through"]=["Informe a data final no formato yyyy-MM-dd."];if(errors.Count>0)return Results.ValidationProblem(errors);var r=await service.OccurrencesAsync(workspaceId,id,uid,f!.Value,t!.Value,ct);if(r.NotFound)return Results.NotFound();if(r.Error is not null)return Results.ValidationProblem(new Dictionary<string,string[]>{{"period",[r.Error]}});return Results.Ok(r.Items!.Select(x=>new OccurrenceResponse(x.RecurrenceId,x.Sequence,x.Date,Money.Format(x.Amount),x.Description,x.Type,x.IsEstimated,x.AccountId,x.CategoryId,x.CreditCardId)));}
    private static async Task<IResult> Materialize(Guid workspaceId,Guid id,MaterializeRequest? request,CurrentUser user,FinancialRecurrenceService service,CancellationToken ct){if(await user.GetUserIdAsync(ct) is not{ } uid)return Results.Unauthorized();var errors=new Dictionary<string,string[]>();var from=IsoDateQuery.Parse(request?.From,"from",errors);var through=IsoDateQuery.Parse(request?.Through,"through",errors);if(errors.Count>0||from is null||through is null){if(from is null)errors["from"]=["Informe from no formato yyyy-MM-dd."];if(through is null)errors["through"]=["Informe through no formato yyyy-MM-dd."];return Results.ValidationProblem(errors);}var result=await service.MaterializeAsync(workspaceId,id,uid,from,through,ct);if(result.NotFound)return Results.NotFound();if(result.Errors is not null)return Results.ValidationProblem(result.Errors);if(result.Conflict is not null)return Results.Conflict(new{title=result.Conflict});var value=result.Result!;return Results.Ok(new MaterializationResponse(value.RecurrenceId,value.CreatedCount,value.ExistingCount,value.Items.Select(MaterializationItemResponse.From).ToList()));}
    private static async Task<IResult> Materializations(Guid workspaceId,Guid id,string? from,string? through,CurrentUser user,FinancialRecurrenceService service,CancellationToken ct){if(await user.GetUserIdAsync(ct) is not{ } uid)return Results.Unauthorized();var errors=new Dictionary<string,string[]>();var f=IsoDateQuery.Parse(from,"from",errors);var t=IsoDateQuery.Parse(through,"through",errors);if(f is null)errors["from"]=["Informe from no formato yyyy-MM-dd."];if(t is null)errors["through"]=["Informe through no formato yyyy-MM-dd."];if(errors.Count>0)return Results.ValidationProblem(errors);var result=await service.MaterializationsAsync(workspaceId,id,uid,f,t,ct);if(result.NotFound)return Results.NotFound();if(result.Error is not null)return Results.ValidationProblem(new Dictionary<string,string[]>{{"period",[result.Error]}});return Results.Ok(result.Items!.Select(MaterializationViewResponse.From));}
    private static async Task<IResult> ConfirmCompetenceAmount(Guid workspaceId,Guid id,string competence,ConfirmCompetenceAmountRequest? request,CurrentUser user,FinancialRecurrenceService service,CancellationToken ct){if(await user.GetUserIdAsync(ct) is not{ } uid)return Results.Unauthorized();var r=await service.ConfirmCompetenceAmountAsync(workspaceId,id,uid,competence,request?.Amount,ct);if(r.NotFound)return Results.NotFound();if(r.Errors is not null)return Results.ValidationProblem(r.Errors);if(r.Conflict is not null)return Results.Problem(statusCode:409,title:r.Conflict);var v=r.Result!;return Results.Ok(new CompetenceAmountResponse(v.RecurrenceId,v.Competence.ToString("yyyy-MM"),v.PlannedTransactionId,v.DueDate,Money.Format(v.BaseAmount),Money.Format(v.AdjustedAmount),Money.Format(v.ConfirmedAmount),v.ConfirmedAt,v.Created,v.Source));}
    private static async Task<IResult> LinkBankTransaction(Guid workspaceId,Guid id,string competence,LinkBankTransactionRequest? request,CurrentUser user,FinancialRecurrenceService service,CancellationToken ct){if(await user.GetUserIdAsync(ct) is not{ } uid)return Results.Unauthorized();var r=await service.LinkBankTransactionAsync(workspaceId,id,uid,competence,request?.TransactionId,ct);if(r.NotFound)return Results.NotFound();if(r.Errors is not null)return Results.ValidationProblem(r.Errors);if(r.Conflict is not null)return Results.Problem(statusCode:409,title:r.Conflict);var v=r.Result!;return Results.Ok(new CompetenceAmountResponse(v.RecurrenceId,v.Competence.ToString("yyyy-MM"),v.PlannedTransactionId,v.DueDate,Money.Format(v.BaseAmount),Money.Format(v.AdjustedAmount),Money.Format(v.ConfirmedAmount),v.ConfirmedAt,v.Created,v.Source));}
    private static async Task<IResult> BankCandidates(Guid workspaceId,Guid id,string competence,CurrentUser user,FinancialRecurrenceService service,CancellationToken ct){if(await user.GetUserIdAsync(ct) is not{ } uid)return Results.Unauthorized();var r=await service.BankCandidatesAsync(workspaceId,id,uid,competence,ct);if(r.NotFound)return Results.NotFound();if(r.Errors is not null)return Results.ValidationProblem(r.Errors);return Results.Ok(r.Items!.Select(x=>new BankCandidateResponse(x.TransactionId,x.Date,Money.Format(x.Amount),x.Description,x.Status)));}
    private static async Task<IResult> ReviewCandidates(Guid workspaceId,Guid id,string competence,CurrentUser user,FinancialRecurrenceService service,CancellationToken ct)
    {
        if (await user.GetUserIdAsync(ct) is not { } uid) return Results.Unauthorized();
        var r = await service.ReviewSettlementCandidatesAsync(workspaceId, id, uid, competence, ct);
        if (r.NotFound) return Results.NotFound();
        if (r.Errors is not null) return Results.ValidationProblem(r.Errors);
        return Results.Ok(r.Items!.Select(x => new ReviewCandidateResponse(x.TransactionId, x.Date, Money.Format(x.Amount), x.Description, x.AccountName)));
    }
    private static async Task<IResult> SettleReview(Guid workspaceId,Guid id,string competence,SettleReviewRequest? request,CurrentUser user,FinancialRecurrenceService service,CancellationToken ct)
    {
        if (await user.GetUserIdAsync(ct) is not { } uid) return Results.Unauthorized();
        var r = await service.SettleReviewAsync(workspaceId, id, uid, competence, request?.TransactionId, ct);
        return ReviewOutcome(r.Outcome, r.Errors, r.NotFound, "transactionId");
    }
    private static async Task<IResult> UnsettleReview(Guid workspaceId,Guid id,string competence,CurrentUser user,FinancialRecurrenceService service,CancellationToken ct)
    {
        if (await user.GetUserIdAsync(ct) is not { } uid) return Results.Unauthorized();
        var r = await service.UnsettleReviewAsync(workspaceId, id, uid, competence, ct);
        return ReviewOutcome(r.Outcome, r.Errors, r.NotFound, "competence");
    }
    private static IResult ReviewOutcome(ReviewSettlementOutcome? outcome, IDictionary<string,string[]>? errors, bool notFound, string field) =>
        notFound ? Results.NotFound()
        : errors is not null ? Results.ValidationProblem(errors)
        : outcome!.Status switch
        {
            ReviewSettlementStatus.Ok => Results.NoContent(),
            ReviewSettlementStatus.Invalid => Results.ValidationProblem(new Dictionary<string,string[]> { [field] = [outcome.Message!] }),
            _ => Results.Problem(statusCode: 409, title: outcome.Message),
        };
    private static IResult Result(RecurrenceOperationResult r,Func<RecurrenceDto,IResult> ok)=>r.Access switch{RecurrenceAccess.NotFound=>Results.NotFound(),RecurrenceAccess.Invalid=>Results.ValidationProblem(r.Errors!),RecurrenceAccess.Conflict=>Results.Problem(statusCode:409,title:r.Message),_=>ok(r.Recurrence!)};
    private static RecurrenceInput ToInput(RecurrenceRequest? x)=>new(x?.AccountId,x?.CategoryId,x?.Type,x?.Description,x?.Amount,x?.IsEstimated??false,x?.Frequency,x?.Interval,x?.StartDate,x?.EndDate,x?.OccurrenceCount,x?.DayOfMonth,x?.CreditCardId,x?.ExpenseNature);
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record RecurrenceRequest(Guid? AccountId,Guid? CategoryId,string? Type,string? Description,decimal? Amount,bool IsEstimated,string? Frequency,int? Interval,DateOnly? StartDate,DateOnly? EndDate,int? OccurrenceCount,int? DayOfMonth,Guid? CreditCardId = null,string? ExpenseNature = null);
public sealed record RecurrenceResponse(Guid Id,Guid WorkspaceId,Guid? AccountId,Guid CategoryId,string Type,string Description,string Amount,bool IsEstimated,string Frequency,int Interval,DateOnly StartDate,DateOnly? EndDate,int? OccurrenceCount,int DayOfMonth,string Status,string Currency,DateTimeOffset CreatedAt,DateTimeOffset UpdatedAt,DateTimeOffset? ArchivedAt,Guid? CreditCardId = null,string ExpenseNature = "Undefined")
{public static RecurrenceResponse From(RecurrenceDto x)=>new(x.Id,x.WorkspaceId,x.AccountId,x.CategoryId,x.Type.ToString(),x.Description,Money.Format(x.Amount),x.IsEstimated,x.Frequency.ToString(),x.Interval,x.StartDate,x.EndDate,x.OccurrenceCount,x.DayOfMonth,x.Status.ToString(),x.Currency,x.CreatedAt,x.UpdatedAt,x.ArchivedAt,x.CreditCardId,x.Nature.ToString());}
public sealed record OccurrenceResponse(Guid RecurrenceId,int Sequence,DateOnly Date,string Amount,string Description,Saldo360.Domain.Categories.CategoryType Type,bool IsEstimated,Guid? AccountId,Guid CategoryId,Guid? CreditCardId = null);
public sealed record MaterializeRequest(string? From,string? Through);
public sealed record MaterializationResponse(Guid RecurrenceId,int CreatedCount,int ExistingCount,IReadOnlyList<MaterializationItemResponse> Items);
public sealed record MaterializationItemResponse(int OccurrenceNumber,DateOnly ScheduledDate,Guid? PlannedTransactionId,DateOnly? PlannedDate,string? Amount,string? Status,string Result,Guid? CreditCardPurchaseId = null)
{ public static MaterializationItemResponse From(MaterializationItemDto x)=>new(x.OccurrenceNumber,x.ScheduledDate,x.PlannedTransactionId,x.PlannedDate,x.Amount is { } amount?Money.Format(amount):null,x.Status?.ToString(),x.Result,x.CreditCardPurchaseId); }
public sealed record MaterializationViewResponse(int OccurrenceNumber,DateOnly ScheduledDate,Guid? PlannedTransactionId,DateOnly? PlannedDate,string? Amount,string? Status,Guid? CreditCardPurchaseId = null)
{ public static MaterializationViewResponse From(MaterializationQueryItem x)=>new(x.OccurrenceNumber,x.ScheduledDate,x.PlannedTransactionId,x.PlannedDate,x.Amount is { } amount?Money.Format(amount):null,x.Status?.ToString(),x.CreditCardPurchaseId); }
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ConfirmCompetenceAmountRequest(decimal? Amount);
public sealed record CompetenceAmountResponse(Guid RecurrenceId,string Competence,Guid PlannedTransactionId,DateOnly DueDate,string BaseAmount,string AdjustedAmount,string ConfirmedAmount,DateTimeOffset ConfirmedAt,bool Created,string Source = "Manual");
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record LinkBankTransactionRequest(Guid? TransactionId);
public sealed record SettleReviewRequest(Guid? TransactionId);
public sealed record ReviewCandidateResponse(Guid TransactionId,DateOnly Date,string Amount,string Description,string AccountName);
public sealed record BankCandidateResponse(Guid TransactionId,DateOnly Date,string Amount,string Description,string Status);
public sealed record RecurrenceNextOccurrenceResponse(Guid RecurrenceId,DateOnly Date,string Amount);
public sealed record RecurrenceSummaryResponse(DateOnly Today,string Competence,int ActiveCount,int PausedCount,string ExpenseInMonth,string IncomeInMonth,int DueInNextSevenDays,IReadOnlyList<RecurrenceNextOccurrenceResponse> Next)
{
    public static RecurrenceSummaryResponse From(RecurrenceSummaryDto x)=>new(x.Today,x.Competence,x.ActiveCount,x.PausedCount,Money.Format(x.ExpenseInMonth),Money.Format(x.IncomeInMonth),x.DueInNextSevenDays,
        x.Next.Select(n=>new RecurrenceNextOccurrenceResponse(n.RecurrenceId,n.Date,Money.Format(n.Amount))).ToList());
}
