using Microsoft.Extensions.DependencyInjection;
using Saldo360.Application.Categories;
using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Saldo360.Application.Classification;
using Saldo360.Application.Pluggy;
using Saldo360.Domain.Categories;
using Saldo360.Domain.Common;
using Saldo360.Domain.CreditCards;
using Saldo360.Domain.Pluggy;
using Saldo360.Infrastructure.Pluggy;
using Saldo360.Tests.Support;

namespace Saldo360.Tests.Pluggy;

/// <summary>
/// T09.3.1: categorização híbrida (manual → regras → categoria Pluggy → IA) dos lançamentos importados. API real sobre PostgreSQL; a Pluggy e o
/// fallback de IA são simulados: nenhuma chamada externa. Valores, datas e saldos dos lançamentos nunca podem mudar.
/// </summary>
[Collection(PostgresSecondaryCollection.Name)]
[Trait("Category", "CORE")]
[Trait("Area", "Pluggy")]
[Trait("Dependency", "PostgreSQL")]
public sealed class PluggyCategorizationIntegrationTests(PostgresFixture postgres) : PluggyApiTestBase(postgres)
{
    private static readonly DateOnly Today = BusinessCalendar.Today(DateTimeOffset.UtcNow);
    private static string D(int daysAgo) => Today.AddDays(-daysAgo).ToString("yyyy-MM-dd");

    private sealed record Ctx(string Session, Guid Workspace, HttpClient Client, Guid Connection);

    private static PluggyTransaction Tx(string id, string account, int daysAgo, decimal amount, string? operation = "CARTAO", string description = "Mercado", string? category = "Groceries",
        PluggyCardMetadata? card = null, string? type = null) =>
        FakePluggyClient.Transaction(id, account, D(daysAgo), amount, "POSTED", card) with
        {
            OperationType = operation, Description = description, DescriptionRaw = description.ToUpperInvariant(), Type = type ?? (amount < 0 ? "DEBIT" : "CREDIT"), Category = category,
        };

    private static string Integration(Guid workspace) => $"/api/financial-workspaces/{workspace}/pluggy-integration";

    [Fact]
    public async Task StructuredOperationsCategorizeFeesAndYieldDuringSyncWithoutTurningRedemptionIntoIncome()
    {
        var c = await ArrangeAsync("structured-bank-operations", link: false);
        Pluggy.TransactionsByAccount[BankA] =
        [
            Tx("fee", BankA, 3, -8m, operation: "PACOTE_TARIFA_SERVICOS", category: null),
            Tx("yield", BankA, 2, 5m, operation: "RENDIMENTO_APLIC_FINANCEIRA", category: null),
            Tx("redemption", BankA, 1, 80m, operation: "RESGATE_APLIC_FINANCEIRA", category: null),
        ];
        await CreateCategoryAsync(c, "Tarifas e juros", "Expense");
        await CreateCategoryAsync(c, "Rendimentos", "Income");
        await LinkBankAsync(c);
        await SyncAsync(c);

        var categories = await CategoriesByImportedAsync(c.Workspace);
        Assert.Equal(("Tarifas e juros", PluggyCategorySource.Rule), categories["fee"]);
        Assert.Equal(("Rendimentos", PluggyCategorySource.Rule), categories["yield"]);
        Assert.DoesNotContain("redemption", categories.Keys);
        Assert.Equal(2, (await MoneySnapshotAsync(c.Workspace)).Length);
    }

    [Fact]
    public async Task HouseholdBillsAndInterestUseStandardCategoriesInSyncAndWhenReprocessingTheQueue()
    {
        var c = await ArrangeAsync("standard-category-rules", link: false);
        Pluggy.TransactionsByAccount[BankA] =
        [
            Tx("water", BankA, 6, -80m, operation: "CONVENIO_ARRECADACAO", description: "Débito automático AGUAS", category: "Water"),
            Tx("phone", BankA, 5, -90m, operation: "CONVENIO_ARRECADACAO", description: "Débito automático TELEFONIA", category: "Telecommunications"),
            Tx("interest", BankA, 4, -70m, operation: "OUTROS", description: "JUROS LIMITE DA CONTA", category: "Interests charged"),
            Tx("shop", BankA, 3, -15m, description: "Compra débito LOJA", category: "Shopping"),
        ];
        await LinkBankAsync(c);
        await SyncAsync(c);
        await RunAsync(c);
        Assert.All(await CategoriesByImportedAsync(c.Workspace), item => Assert.Null(item.Value.Category)); // sem as categorias, tudo espera na fila
        var before = await MoneySnapshotAsync(c.Workspace);

        foreach (var name in new[] { "Contas da casa", "Internet e telefonia", "Juros e multas" }) await CreateCategoryAsync(c, name, "Expense");
        await RunAsync(c);
        var queue = await CategoriesByImportedAsync(c.Workspace);
        Assert.Equal("Contas da casa", queue["water"].Item1);
        Assert.Equal("Internet e telefonia", queue["phone"].Item1);
        Assert.Equal("Juros e multas", queue["interest"].Item1);
        Assert.Null(queue["shop"].Item1);
        Assert.Equal(before, await MoneySnapshotAsync(c.Workspace));

        // Movimento novo já entra categorizado na sincronização, sem passar pela fila; repetir não muda nada.
        Pluggy.TransactionsByAccount[BankA] = [.. Pluggy.TransactionsByAccount[BankA],
            Tx("phone-next", BankA, 1, -91m, operation: "CONVENIO_ARRECADACAO", description: "Débito automático TELEFONIA", category: "Telecommunications")];
        await SyncAsync(c);
        var synced = await CategoriesByImportedAsync(c.Workspace);
        Assert.Equal(("Internet e telefonia", PluggyCategorySource.Rule), synced["phone-next"]);
        await SyncAsync(c);
        var counts = (await RunAsync(c)).GetProperty("counts");
        Assert.Equal(synced.OrderBy(x => x.Key), (await CategoriesByImportedAsync(c.Workspace)).OrderBy(x => x.Key));

        // O resumo conta também o que a regra categorizou: cada lançamento aparece em uma origem e a soma fecha com o total.
        int Count(string name) => counts.GetProperty(name).GetInt32();
        Assert.Equal((5, 2, 2, 1), (Count("total"), Count("pluggy"), Count("rule"), Count("needsReview")));
        Assert.Equal(Count("total"), Count("manual") + Count("pluggy") + Count("rule") + Count("ai") + Count("needsReview") + Count("notEvaluated"));
    }

    [Fact]
    public async Task CategoryBatchRequiresCurrentPreviewAndPreservesAllCashAmounts()
    {
        var c = await ArrangeAsync("categorization-batch", link: false);
        Pluggy.TransactionsByAccount[BankA] =
        [
            Tx("b1", BankA, 3, -8.50m, description: "Loja Zeta", category: "Mystery Category"),
            Tx("b2", BankA, 2, -2.50m, description: "Loja Zeta", category: "Mystery Category"),
        ];
        var category = await CreateCategoryAsync(c, "Cafeteria", "Expense");
        await LinkBankAsync(c);
        await SyncAsync(c);
        await RunAsync(c);
        var before = await MoneySnapshotAsync(c.Workspace);
        var url = $"{Integration(c.Workspace)}/classification-review";
        var preview = await JsonOf(await Send(c.Client, HttpMethod.Get, $"{url}?kind=category", c.Session));
        var group = Assert.Single(preview.GetProperty("groups").EnumerateArray());
        var postingIds = group.GetProperty("postingIds").EnumerateArray().Select(id => id.GetGuid()).ToArray();
        Assert.Equal("11.00", group.GetProperty("amount").GetString());

        Assert.Equal(HttpStatusCode.Conflict, (await PostAsync(c, $"{url}/batch", new { postingIds, categoryId = category, previewAmount = "10.00" })).StatusCode);
        var request = new { postingIds, categoryId = category, previewAmount = "11.00" };
        var result = await PostAsync(c, $"{url}/batch", request);
        Assert.Equal(HttpStatusCode.OK, result.StatusCode);
        Assert.Equal(2, (await JsonOf(result)).GetProperty("applied").GetInt32());
        Assert.Equal(HttpStatusCode.Conflict, (await PostAsync(c, $"{url}/batch", request)).StatusCode);
        await SyncAsync(c);
        Assert.Equal(before, await MoneySnapshotAsync(c.Workspace));
        Assert.All(await CategoriesByImportedAsync(c.Workspace), item => Assert.Equal(("Cafeteria", PluggyCategorySource.User), item.Value));
    }

    [Fact]
    public async Task AMarketplaceBatchTakesOnlyTheChosenPurchasesAndNeverTeachesTheStore()
    {
        var c = await ArrangeAsync("categorization-marketplace", link: false);
        PluggyTransaction Buy(string id, int days, decimal amount, string description) => Tx(id, BankA, days, -amount, "CARTAO", description, "Shopping");
        Pluggy.TransactionsByAccount[BankA] =
        [
            Buy("m1", 5, 10.10m, "Compra débito AMAZON BR A"), Buy("m2", 4, 20.20m, "Compra débito AMAZON BR B"), Buy("m3", 3, 30m, "Compra débito AMAZON MARKETPLACE"),
            Buy("z1", 5, 1m, "Compra débito LOJA ZETA"), Buy("z2", 4, 2m, "Compra débito LOJA ZETA"),
        ];
        var books = await CreateCategoryAsync(c, "Livros", "Expense");
        await LinkBankAsync(c);
        await SyncAsync(c);
        await RunAsync(c);
        var before = await MoneySnapshotAsync(c.Workspace);
        var url = $"{Integration(c.Workspace)}/classification-review";
        async Task<List<JsonElement>> GroupsAsync() => (await JsonOf(await Send(c.Client, HttpMethod.Get, $"{url}?kind=category", c.Session))).GetProperty("groups").EnumerateArray().Select(g => g.Clone()).ToList();
        Task<HttpResponseMessage> BatchAsync(Guid[] postingIds, string previewAmount, bool learnMerchant = false) => PostAsync(c, $"{url}/batch", new { postingIds, categoryId = books, previewAmount, learnMerchant });
        static Guid[] Ids(JsonElement group) => group.GetProperty("postingIds").EnumerateArray().Select(id => id.GetGuid()).ToArray();

        var groups = await GroupsAsync();
        var amazon = groups.Single(g => g.GetProperty("description").GetString() == "Amazon");
        var store = groups.Single(g => g.GetProperty("description").GetString()!.EndsWith("LOJA ZETA", StringComparison.Ordinal));
        Assert.Equal(("60.30", 3, false), (amazon.GetProperty("amount").GetString(), amazon.GetProperty("count").GetInt32(), amazon.GetProperty("canLearnMerchant").GetBoolean()));
        var items = amazon.GetProperty("items").EnumerateArray().ToDictionary(i => i.GetProperty("description").GetString()!, i => i.GetProperty("postingId").GetGuid());
        Guid[] chosen = [items["Compra débito AMAZON BR A"], items["Compra débito AMAZON BR B"]];

        // O total confirmado é o dos movimentos escolhidos; grupo comum continua exigindo o grupo inteiro; marketplace não ensina; e um lote nunca mistura grupos.
        Assert.Equal(HttpStatusCode.Conflict, (await BatchAsync(chosen, "60.30")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await BatchAsync([Ids(store)[0]], "1.00")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await BatchAsync([chosen[0], Ids(store)[0]], "11.10")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await BatchAsync([], "0.00")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await BatchAsync(chosen, "30.30", learnMerchant: true)).StatusCode);
        var applied = await BatchAsync(chosen, "30.30");
        Assert.Equal(HttpStatusCode.OK, applied.StatusCode);
        Assert.Equal(2, (await JsonOf(applied)).GetProperty("applied").GetInt32());
        Assert.Equal(before, await MoneySnapshotAsync(c.Workspace)); // só a categoria muda

        Pluggy.TransactionsByAccount[BankA].Add(Buy("m4", 1, 40m, "Compra débito AMAZON BR A"));
        await SyncAsync(c);
        await RunAsync(c);
        var after = await CategoriesByImportedAsync(c.Workspace);
        Assert.Equal((("Livros", PluggyCategorySource.User), ("Livros", PluggyCategorySource.User)), (after["m1"], after["m2"]));
        Assert.Null(after["m3"].Item1);
        Assert.Null(after["m4"].Item1);
        Assert.Equal((2, "70.00"), (await GroupsAsync()).Where(g => g.GetProperty("description").GetString() == "Amazon").Select(g => (g.GetProperty("count").GetInt32(), g.GetProperty("amount").GetString()!)).Single());
    }

    private async Task<Ctx> ArrangeAsync(string user, bool link = true, bool seedCatalog = false)
    {
        var session = await SignInAsync(user);
        var workspace = await CreateWorkspaceAsync(session);
        // A categorização só usa categorias locais: o orçamento já tem as que os cenários esperam (nada é criado pela integração).
        if (seedCatalog)
        {
            foreach (var (seedName, seedType) in new[] { ("Alimentação", "Expense"), ("Salário", "Income"), ("Restaurantes", "Expense") })
                Assert.Equal(HttpStatusCode.Created, (await SendWithCsrfAsync(HttpMethod.Post, $"/api/financial-workspaces/{workspace.Id}/categories", session, new { name = seedName, type = seedType })).StatusCode);
        }
        var client = LabClient();
        var connection = await LinkAsync(client, session, workspace.Id, ItemA, "Itaú PF");
        Pluggy.TransactionPageSize = 50;
        Pluggy.TransactionsByAccount[BankA] =
        [
            Tx("g1", BankA, 9, -10.25m, description: "Mercado Central"),
            Tx("g2", BankA, 8, -20m, description: "Mercado Bairro"),
            Tx("sal", BankA, 7, 1500m, "OUTROS", "Empresa X Pagamento", "Salary"),
            Tx("cc", BankA, 6, -50m, "BOLETO", "Debito automatico X", "Credit card payment"),
            Tx("sp", BankA, 5, -30m, "OUTROS", "Entre contas", "Same person transfer"),
            Tx("unk", BankA, 4, -15m, "CARTAO", "Loja Zeta", "Mystery Category"),
            Tx("pix", BankA, 3, -40m, "PIX", "PIX ENVIADO MARIA SOUZA", "Transfer - PIX"),
        ];
        var ctx = new Ctx(session, workspace.Id, client, connection);
        if (link) await LinkBankAsync(ctx);
        return ctx;
    }

    private Task<HttpResponseMessage> PostAsync(Ctx c, string url, object? body = null) => Send(c.Client, HttpMethod.Post, url, c.Session, body ?? new { });

    private async Task<Guid> PayerAsync(Ctx c)
    {
        var response = await PostAsync(c, $"/api/financial-workspaces/{c.Workspace}/accounts", new { name = "Pagadora " + Guid.NewGuid().ToString("N")[..6], type = "Checking", financialScope = "PF" });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await JsonOf(response)).GetProperty("id").GetGuid();
    }

    private async Task<JsonElement> LinkBankAsync(Ctx c)
    {
        var response = await PostAsync(c, $"{Integration(c.Workspace)}/links", new { connectionId = c.Connection, pluggyAccountId = BankA, mode = "CreateNew", name = "Itaú corrente", financialScope = "PF" });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await JsonOf(response);
    }

    private async Task SyncAsync(Ctx c)
    {
        var response = await PostAsync(c, $"{Root(c.Workspace)}/connections/{c.Connection}/sync");
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        Assert.Equal(0, (await JsonOf(response)).GetProperty("errors").GetInt32());
    }

    private async Task<Guid> CreateCategoryAsync(Ctx c, string name, string type)
    {
        var response = await Send(c.Client, HttpMethod.Post, $"/api/financial-workspaces/{c.Workspace}/categories", c.Session, new { name, type });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await JsonOf(response)).GetProperty("id").GetGuid();
    }

    private async Task<JsonElement> RunAsync(Ctx c, object? body = null)
    {
        var response = await PostAsync(c, $"{Integration(c.Workspace)}/categorization/run", body ?? new { });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await JsonOf(response);
    }

    /// <summary>Retrato do que NUNCA pode mudar: valor, data, tipo, conta e descrição dos lançamentos ativos.</summary>
    private async Task<string[]> MoneySnapshotAsync(Guid workspace)
    {
        await using var db = Db();
        return (await db.FinancialTransactions.AsNoTracking().Where(t => t.WorkspaceId == workspace && !t.IsCancelled).ToListAsync())
            .Select(t => $"{t.Description}|{t.Type}|{t.Amount}|{t.TransactionDate}|{t.AccountId}").Order().ToArray();
    }

    private async Task<Dictionary<string, (string? Category, PluggyCategorySource Source)>> CategoriesByImportedAsync(Guid workspace)
    {
        await using var db = Db();
        var rows = await (from p in db.PluggyPostings.AsNoTracking()
                          join i in db.PluggyImportedTransactions.AsNoTracking() on p.ImportedTransactionId equals i.Id
                          where p.WorkspaceId == workspace && p.Kind == PluggyPostingKind.BankMovement
                          select new { i.PluggyTransactionId, p.FinancialTransactionId, p.CategorySource }).ToListAsync();
        var result = new Dictionary<string, (string?, PluggyCategorySource)>();
        foreach (var r in rows)
        {
            var name = await db.FinancialTransactions.AsNoTracking().Where(t => t.Id == r.FinancialTransactionId)
                .Select(t => db.FinancialCategories.Where(c => c.Id == t.CategoryId).Select(c => c.Name).FirstOrDefault()).SingleAsync();
            result[r.PluggyTransactionId] = (name, r.CategorySource);
        }
        return result;
    }

    // ---- Local: regras + categoria Pluggy + criação controlada + retroativo ---------------------------------------------------

    [Fact]
    public async Task RetroactiveLocalRunMapsPluggyCategoriesReusesEquivalentOnesNeverCreatesAndNeverTouchesMoney()
    {
        var c = await ArrangeAsync("t931-local");
        await SyncAsync(c);
        var existingFood = await CreateCategoryAsync(c, "Alimentacao ", "Expense"); // equivalente a "Alimentação" (acento, espaço)
        var before = await MoneySnapshotAsync(c.Workspace);
        Assert.All((await CategoriesByImportedAsync(c.Workspace)).Values, v => Assert.Null(v.Category)); // nada categorizado ainda

        var result = await RunAsync(c);

        var categories = await CategoriesByImportedAsync(c.Workspace);
        Assert.Equal(("Alimentacao", PluggyCategorySource.Pluggy), categories["g1"]);
        Assert.Equal(("Alimentacao", PluggyCategorySource.Pluggy), categories["g2"]);
        Assert.Equal((null, PluggyCategorySource.None), categories["sal"]); // "Salário" não existe localmente: nada é criado, o movimento fica em revisão
        // Movimentos especiais: decididos por regra, sem categoria de consumo.
        Assert.Equal((null, PluggyCategorySource.None), categories["cc"]);
        Assert.Equal((null, PluggyCategorySource.None), categories["sp"]);
        // Sem evidência estruturada nem IA: ficam sem categoria, para revisão.
        Assert.Equal((null, PluggyCategorySource.None), categories["unk"]);
        Assert.Equal((null, PluggyCategorySource.None), categories["pix"]);
        await using (var db = Db())
        {
            var names = await db.FinancialCategories.AsNoTracking().Where(x => x.WorkspaceId == c.Workspace).Select(x => x.Name).OrderBy(x => x).ToListAsync();
            Assert.Equal(["Alimentacao", "Outros"], names); // nada foi criado (nem "Salário"); "Alimentação" não foi duplicada
            Assert.Equal(existingFood, (await db.FinancialCategories.AsNoTracking().SingleAsync(x => x.Name == "Alimentacao")).Id);
        }
        Assert.Equal(before, await MoneySnapshotAsync(c.Workspace)); // valores, datas, contas e saldos intactos
        // As regras (pagamento de fatura, transferência própria, PIX a terceiros) já foram aplicadas pela sincronização ao criar cada lançamento.
        await using (var rules = Db())
        {
            var ruled = await (from p in rules.PluggyPostings.AsNoTracking() join i in rules.PluggyImportedTransactions on p.ImportedTransactionId equals i.Id
                               where new[] { "cc", "sp", "pix" }.Contains(i.PluggyTransactionId) select new { p.CategoryMethodVersion, p.CategoryClassifiedAt }).ToListAsync();
            Assert.Equal(3, ruled.Count(r => r.CategoryMethodVersion!.StartsWith("rule:", StringComparison.Ordinal) && r.CategoryClassifiedAt != null));
        }
        Assert.Equal((2, 0, 0, 2), (result.GetProperty("pluggy").GetInt32(), result.GetProperty("rule").GetInt32(), result.GetProperty("categoriesCreated").GetInt32(), result.GetProperty("unresolved").GetInt32()));
        Assert.Equal(0, Ai.Calls); // etapa local nunca consulta a IA

        // A categoria local agora também está vinculada ao posting de classificação; a exclusão explica essa origem e não deixa o vínculo órfão.
        var deletion = await Send(c.Client, HttpMethod.Delete, $"/api/financial-workspaces/{c.Workspace}/categories/{existingFood}", c.Session);
        Assert.Equal(HttpStatusCode.Conflict, deletion.StatusCode);
        using (var deletionBody = JsonDocument.Parse(await deletion.Content.ReadAsStringAsync()))
            Assert.Contains(deletionBody.RootElement.GetProperty("impact").GetProperty("references").EnumerateArray(),
                reference => reference.GetProperty("source").GetString() == "pluggyPostings");

        // A API de lançamentos expõe a origem da categoria para a tela: Pluggy para os mapeados, nenhuma para o que ficou sem categoria.
        var page = await JsonOf(await Send(c.Client, HttpMethod.Get, $"/api/financial-workspaces/{c.Workspace}/transactions?pageSize=50", c.Session));
        var items = page.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(2, items.Count(i => i.GetProperty("categorySource").GetString() == "Pluggy" && i.GetProperty("category").ValueKind == JsonValueKind.Object && i.GetProperty("type").GetString() == "Expense"));
        Assert.Contains(items, i => i.GetProperty("category").ValueKind == JsonValueKind.Null && i.GetProperty("categorySource").GetString() == "None" && i.GetProperty("categoryNeedsReview").GetBoolean());
    }


    [Fact]
    public async Task InactiveOrDeletedLocalCategories_AreNeverReactivatedOrRecreatedByTheSyncOrTheCategorization()
    {
        var c = await ArrangeAsync("t931-inativa", seedCatalog: true);
        await using (var seed = Db())
        {
            var food = await seed.FinancialCategories.AsNoTracking().SingleAsync(x => x.Name == "Alimentação");
            var salary = await seed.FinancialCategories.AsNoTracking().SingleAsync(x => x.Name == "Salário");
            Assert.Equal(HttpStatusCode.OK, (await Send(c.Client, HttpMethod.Put, $"/api/financial-workspaces/{c.Workspace}/categories/{food.Id}", c.Session, new { name = "Alimentação", isActive = false })).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await Send(c.Client, HttpMethod.Delete, $"/api/financial-workspaces/{c.Workspace}/categories/{salary.Id}", c.Session)).StatusCode);
        }
        var before = await Db().FinancialCategories.AsNoTracking().OrderBy(x => x.Name).Select(x => new { x.Id, x.Name, x.IsActive }).ToListAsync();

        await SyncAsync(c);
        await RunAsync(c);
        await RunAsync(c);

        var categories = await CategoriesByImportedAsync(c.Workspace);
        Assert.Equal((null, PluggyCategorySource.None), categories["g1"]); // inativa: não é oferecida, o movimento fica sem categoria local
        Assert.Equal((null, PluggyCategorySource.None), categories["sal"]); // excluída: não é recriada
        await using var db = Db();
        Assert.Equal(before, await db.FinancialCategories.AsNoTracking().OrderBy(x => x.Name).Select(x => new { x.Id, x.Name, x.IsActive }).ToListAsync());
        Assert.Equal(PluggyCategorySource.None, (await CategoriesByImportedAsync(c.Workspace))["unk"].Source);
    }

    [Fact]
    public async Task RealCatalog_DeletedDefaultCategoriesNeverReappear_AfterSyncAndCategorization_AndClassifiedOnesAreProtected()
    {
        var session = await SignInAsync("t931-catalogo-real");
        var client = LabClient(configure: services =>
            services.AddSingleton<IDefaultCategoryCatalog>(StandardDefaultCategoryCatalog.Instance));
        var workspace = (await JsonOf(await Send(client, HttpMethod.Post, "/api/me/financial-workspace", session))).GetProperty("id").GetGuid();
        var categoriesUrl = $"/api/financial-workspaces/{workspace}/categories";
        var all = (await JsonOf(await Send(client, HttpMethod.Get, categoriesUrl, session))).EnumerateArray().ToList();
        Assert.Equal(49, all.Count);
        var food = all.Single(x => x.GetProperty("name").GetString() == "Alimentação").GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.NoContent, (await Send(client, HttpMethod.Delete, $"{categoriesUrl}/{food}?confirmSubcategories=true", session)).StatusCode);

        var connection = await LinkAsync(client, session, workspace, ItemA, "Itaú PF");
        Pluggy.TransactionPageSize = 50;
        Pluggy.TransactionsByAccount[BankA] =
        [
            Tx("g1", BankA, 9, -10.25m, description: "Mercado Central"),
            Tx("sal", BankA, 7, 1500m, "OUTROS", "Empresa X Pagamento", "Salary"),
        ];
        var c = new Ctx(session, workspace, client, connection);
        await LinkBankAsync(c);
        await SyncAsync(c);
        await RunAsync(c);
        await RunAsync(c, new { force = true });

        var after = (await JsonOf(await Send(client, HttpMethod.Get, categoriesUrl, session))).EnumerateArray().ToList();
        Assert.Equal(46, after.Count); // nada recriado: as 49 menos Alimentação e as suas 2 subcategorias
        Assert.DoesNotContain(after, x => x.GetProperty("name").GetString() is "Alimentação" or "Mercado e feira" or "Refeições fora e delivery");
        var imported = await CategoriesByImportedAsync(workspace);
        Assert.Equal((null, PluggyCategorySource.None), imported["g1"]); // categoria de origem preservada como informação; sem local, fica para revisão
        Assert.Equal(("Salário", PluggyCategorySource.Pluggy), imported["sal"]); // existe localmente (catálogo): é aplicada

        // A categoria aplicada pela Pluggy agora tem vínculo (lançamento e classificação importada): não pode ser excluída.
        var salary = after.Single(x => x.GetProperty("name").GetString() == "Salário").GetProperty("id").GetGuid();
        var refused = await Send(client, HttpMethod.Delete, $"{categoriesUrl}/{salary}", session);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Contains((await JsonOf(refused)).GetProperty("impact").GetProperty("references").EnumerateArray(), r => r.GetProperty("source").GetString() == "pluggyPostings");
    }
    [Fact]
    public async Task ReRunningIsIdempotentAndDoesNotReprocessWhatWasAlreadyClassified()
    {
        var c = await ArrangeAsync("t931-idem", seedCatalog: true);
        await SyncAsync(c);
        await RunAsync(c);
        var before = await MoneySnapshotAsync(c.Workspace);
        await using var db = Db();
        var stamps = await db.PluggyPostings.AsNoTracking().Select(p => new { p.Id, p.CategoryClassifiedAt }).ToDictionaryAsync(p => p.Id, p => p.CategoryClassifiedAt);

        var second = await RunAsync(c);

        Assert.Equal((0, 0, 0, 0, 0), (second.GetProperty("pluggy").GetInt32(), second.GetProperty("rule").GetInt32(), second.GetProperty("ai").GetInt32(), second.GetProperty("categoriesCreated").GetInt32(), second.GetProperty("unresolved").GetInt32()));
        Assert.Equal(before, await MoneySnapshotAsync(c.Workspace));
        await using var db2 = Db();
        Assert.Equal(stamps, await db2.PluggyPostings.AsNoTracking().Select(p => new { p.Id, p.CategoryClassifiedAt }).ToDictionaryAsync(p => p.Id, p => p.CategoryClassifiedAt));
        Assert.Equal(4, await db2.FinancialCategories.CountAsync(x => x.WorkspaceId == c.Workspace)); // as 3 semeadas + "Outros"; nenhuma criada pela categorização
    }

    [Fact]
    public async Task ManualCategoryIsPreservedByTheRunAndBySubsequentSyncs()
    {
        var c = await ArrangeAsync("t931-manual", seedCatalog: true);
        await SyncAsync(c);
        var leisure = await CreateCategoryAsync(c, "Lazer", "Expense");
        await using (var db = Db())
        {
            var transactionId = await (from p in db.PluggyPostings join i in db.PluggyImportedTransactions on p.ImportedTransactionId equals i.Id
                                       where i.PluggyTransactionId == "g1" select p.FinancialTransactionId).SingleAsync();
            var response = await Send(c.Client, HttpMethod.Put, $"/api/financial-workspaces/{c.Workspace}/transactions/{transactionId}/category", c.Session, new { categoryId = leisure });
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        var run = await RunAsync(c);
        await SyncAsync(c);
        await RunAsync(c, new { force = true }); // até a execução forçada respeita a escolha do usuário

        var categories = await CategoriesByImportedAsync(c.Workspace);
        Assert.Equal(("Lazer", PluggyCategorySource.User), categories["g1"]);
        Assert.Equal(1, run.GetProperty("manual").GetInt32());
        Assert.Equal(PluggyCategorySource.Pluggy, categories["g2"].Source);
    }

    [Fact]
    public async Task ManualSubcategoryAndExpenseNatureSurviveRepeatedSyncsForcedRunsAndTheAi_AndNothingIsInferredAutomatically()
    {
        var c = await ArrangeAsync("r02-manual-nature");
        await SyncAsync(c);
        var housing = await CreateCategoryAsync(c, "Moradia", "Expense");
        var response = await Send(c.Client, HttpMethod.Post, $"/api/financial-workspaces/{c.Workspace}/categories", c.Session, new { name = "Condomínio", parentCategoryId = housing });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var sub = (await JsonOf(response)).GetProperty("id").GetGuid();
        Guid transactionId;
        await using (var db = Db())
        {
            transactionId = await (from p in db.PluggyPostings join i in db.PluggyImportedTransactions on p.ImportedTransactionId equals i.Id
                                   where i.PluggyTransactionId == "g1" select p.FinancialTransactionId!.Value).SingleAsync();
            // Antes de qualquer decisão do usuário, nada é inferido: tudo que veio do banco nasce "Não definida".
            Assert.All(await db.FinancialTransactions.AsNoTracking().Where(t => t.WorkspaceId == c.Workspace).ToListAsync(), t => Assert.Equal(ExpenseNature.Undefined, t.Nature));
        }
        var url = $"/api/financial-workspaces/{c.Workspace}/transactions/{transactionId}";
        Assert.Equal(HttpStatusCode.OK, (await Send(c.Client, HttpMethod.Put, $"{url}/category", c.Session, new { categoryId = sub })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Send(c.Client, HttpMethod.Put, $"{url}/expense-nature", c.Session, new { expenseNature = "Fixed" })).StatusCode);
        Ai.Available = true;
        Ai.Responder = FakeFinancialClassificationModel.Always("Moradia");

        await RunAsync(c);
        await SyncAsync(c);
        await RunAsync(c, new { force = true });
        await RunAsync(c, new { useAi = true, confirmExternal = true, force = true });

        await using var verify = Db();
        var stored = await verify.FinancialTransactions.AsNoTracking().SingleAsync(t => t.Id == transactionId);
        Assert.Equal((sub, ExpenseNature.Fixed), (stored.CategoryId, stored.Nature));
        Assert.Equal(PluggyCategorySource.User, (await CategoriesByImportedAsync(c.Workspace))["g1"].Source);
        var unmapped = await (from p in verify.PluggyPostings join i in verify.PluggyImportedTransactions on p.ImportedTransactionId equals i.Id
                              where i.PluggyTransactionId == "unk" select p.FinancialTransactionId!.Value).SingleAsync();
        var unmappedTransaction = await verify.FinancialTransactions.AsNoTracking().SingleAsync(t => t.Id == unmapped);
        Assert.Equal(ExpenseNature.Undefined, unmappedTransaction.Nature); // categoria externa desconhecida: continua sem natureza inferida
    }

    [Fact]
    public async Task ThePluggyCategoryMapsToAnExistingSubcategory_AndASubcategoryWhoseMainIsInactiveIsNeverApplied()
    {
        var c = await ArrangeAsync("r02-sub-mapping");
        await SyncAsync(c);
        var general = await CreateCategoryAsync(c, "Despesas gerais", "Expense");
        var response = await Send(c.Client, HttpMethod.Post, $"/api/financial-workspaces/{c.Workspace}/categories", c.Session, new { name = "Alimentação", parentCategoryId = general });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var sub = (await JsonOf(response)).GetProperty("id").GetGuid();

        var run = await RunAsync(c);

        var categories = await CategoriesByImportedAsync(c.Workspace);
        Assert.Equal(("Alimentação", PluggyCategorySource.Pluggy), categories["g1"]);
        await using var db = Db();
        Assert.Equal(1, await db.FinancialCategories.CountAsync(x => x.WorkspaceId == c.Workspace && x.Name == "Alimentação")); // nenhuma principal homônima foi criada
        Assert.Equal(sub, await db.FinancialTransactions.AsNoTracking().Where(t => t.WorkspaceId == c.Workspace && t.Description.Contains("Mercado Central")).Select(t => t.CategoryId!.Value).SingleAsync());

        Assert.Equal(HttpStatusCode.OK, (await Send(c.Client, HttpMethod.Put, $"/api/financial-workspaces/{c.Workspace}/categories/{general}", c.Session, new { name = "Despesas gerais", isActive = false })).StatusCode);
        var posting = await (from p in db.PluggyPostings join i in db.PluggyImportedTransactions on p.ImportedTransactionId equals i.Id
                             where p.WorkspaceId == c.Workspace && i.PluggyTransactionId == "g2" select p).AsNoTracking().SingleAsync();
        var current = await db.FinancialTransactions.AsNoTracking().Where(t => t.Id == posting.FinancialTransactionId).Select(t => t.CategoryId).SingleAsync();
        var ownerId = await db.FinancialWorkspaces.AsNoTracking().Where(w => w.Id == c.Workspace).Select(w => w.OwnerUserId).SingleAsync();
        var applied = await new PluggyCategorizationRepository(db).ApplyAsync(c.Workspace, ownerId, [new(posting.Id, sub, null, null, PluggyCategorySource.AI, "ai:test", "x", false, current)], DateTimeOffset.UtcNow, default);
        Assert.Equal((0, 1), (applied.Applied, applied.SkippedChanged)); // subcategoria de principal inativa: indisponível para nova classificação
        Assert.True(run.GetProperty("pluggy").GetInt32() >= 1);
    }

    [Fact]
    public async Task NewImportedMovementsAreClassifiedLocallyDuringSyncWithoutTheModel()
    {
        var c = await ArrangeAsync("t931-sync", seedCatalog: true);
        await SyncAsync(c);
        await RunAsync(c); // cria "Alimentação" e "Salário"
        Pluggy.TransactionsByAccount[BankA] = [.. Pluggy.TransactionsByAccount[BankA], Tx("g3", BankA, 1, -7m, description: "Padaria Nova"), Tx("pay", BankA, 2, -9m, "BOLETO", "Debito automatico Y", "Credit card payment")];

        await SyncAsync(c);

        var categories = await CategoriesByImportedAsync(c.Workspace);
        Assert.Equal(("Alimentação", PluggyCategorySource.Pluggy), categories["g3"]);
        Assert.Equal((null, PluggyCategorySource.None), categories["pay"]);
        Assert.Equal(0, Ai.Calls); // sincronização nunca depende nem aciona a IA
    }

    private async Task<Ctx> ArrangeCardAsync(string user, decimal billTotal, bool withBill = true, bool seedCatalog = false)
    {
        var c = await ArrangeAsync(user, link: false, seedCatalog: seedCatalog);
        Pluggy.TransactionsByAccount[BankA] = [];
        Pluggy.BillsByAccount[CardA] = withBill ? [new("bill-1", DateTimeOffset.Parse(D(8) + "T00:00:00Z"), billTotal, "BRL", null, null, [], DateTimeOffset.Parse(D(15) + "T00:00:00Z"), [])] : [];
        var billId = withBill ? "bill-1" : null;
        Pluggy.TransactionsByAccount[CardA] =
        [
            Tx("c1", CardA, 20, 150m, "PAGAMENTO", "Restaurante", "Eating out", new(null, null, null, null, billId, "2222", null, null), "DEBIT"),
            Tx("c2", CardA, 19, 50m, "PAGAMENTO", "Coisa", "Strange", new(null, null, null, null, billId, "2222", null, null), "DEBIT"),
        ];
        var response = await PostAsync(c, $"{Integration(c.Workspace)}/links", new { connectionId = c.Connection, pluggyAccountId = CardA, mode = "CreateNew", name = "Cartão", closingDay = 10, dueDay = 18, paymentAccountId = await PayerAsync(c) });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        await SyncAsync(c);
        return c;
    }

    private async Task<string[]> PurchaseCategoriesAsync()
    {
        await using var db = Db();
        var purchases = await db.FinancialCreditCardPurchases.AsNoTracking().OrderBy(p => p.TotalAmount).ToListAsync();
        return purchases.Select(p => $"{p.TotalAmount.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)}:{db.FinancialCategories.Single(x => x.Id == p.CategoryId).Name}").ToArray();
    }

    [Fact]
    public async Task ACardBatchOptInLearnsTheMerchantAcrossSynchronizations()
    {
        var c = await ArrangeCardAsync("learn-merchant", billTotal: 0m, withBill: false);
        PluggyTransaction Purchase(string id, decimal amount, int days, string description) =>
            Tx(id, CardA, days, amount, "PAGAMENTO", description, "Mystery", type: "DEBIT")
                with { Merchant = new("Café Central", null, false, "Coffee shop") };
        Pluggy.TransactionsByAccount[CardA].AddRange([Purchase("teach1", 12m, 5, "Loja Zeta"), Purchase("teach2", 14m, 4, "Loja Zeta")]);
        var categoryId = await CreateCategoryAsync(c, "Cafeteria", "Expense");
        await SyncAsync(c);
        await RunAsync(c);
        var url = $"{Integration(c.Workspace)}/classification-review";
        var preview = await JsonOf(await Send(c.Client, HttpMethod.Get, $"{url}?kind=category", c.Session));
        var group = Assert.Single(preview.GetProperty("groups").EnumerateArray(), g => g.GetProperty("description").GetString() == "Loja Zeta");
        Assert.True(group.GetProperty("canLearnMerchant").GetBoolean());
        var postingIds = group.GetProperty("postingIds").EnumerateArray().Select(id => id.GetGuid()).ToArray();
        Assert.Equal(HttpStatusCode.OK, (await PostAsync(c, $"{url}/batch", new { postingIds, categoryId, previewAmount = "26.00", learnMerchant = true })).StatusCode);

        Pluggy.TransactionsByAccount[CardA].Add(Purchase("next", 18m, 1, "Loja Zeta"));
        await SyncAsync(c);
        Assert.Contains("18.00:Cafeteria", await PurchaseCategoriesAsync());
        await using var db = Db();
        Assert.Equal(2, await db.PluggyPostings.CountAsync(p => p.WorkspaceId == c.Workspace && p.CategoryMethodVersion == PluggyPosting.MerchantLearningMethod));

        var learned = await JsonOf(await Send(c.Client, HttpMethod.Get, $"{url}?kind=category", c.Session));
        var ruleId = Assert.Single(learned.GetProperty("learnedMerchantRules").EnumerateArray()).GetProperty("postingId").GetGuid();
        var newCategory = await CreateCategoryAsync(c, "Refeições", "Expense");
        var edit = await Send(c.Client, HttpMethod.Put, $"{url}/learned/{ruleId}", c.Session, new { categoryId = newCategory });
        Assert.Equal(HttpStatusCode.OK, edit.StatusCode);
        Assert.Equal(2, (await JsonOf(edit)).GetInt32());
        Pluggy.TransactionsByAccount[CardA].Add(Purchase("after-edit", 17m, 1, "Loja Zeta"));
        await SyncAsync(c);
        Assert.Contains("17.00:Refeições", await PurchaseCategoriesAsync());
        var revoke = $"{url}/learned/{ruleId}/revoke";
        Assert.Equal(2, (await JsonOf(await PostAsync(c, revoke))).GetInt32());
        Assert.Equal(0, (await JsonOf(await PostAsync(c, revoke))).GetInt32());
        Pluggy.TransactionsByAccount[CardA].Add(Purchase("after-revoke", 19m, 1, "Loja Zeta"));
        await SyncAsync(c);
        var after = await PurchaseCategoriesAsync();
        Assert.Contains("18.00:Cafeteria", after);
        Assert.Contains("17.00:Refeições", after);
        Assert.Contains("12.00:Cafeteria", after);
        Assert.Contains("19.00:Outros", after);
    }

    /// <summary>Issue #13: sem nome do estabelecimento, uma decisão no grupo vale para as próximas compras iguais da conta; a escolha manual e os valores nunca mudam.</summary>
    [Fact]
    public async Task ADebitStoreIsTaughtByDescriptionAndCanBeDisabled()
    {
        var c = await ArrangeAsync("learn-description", link: false);
        PluggyTransaction Buy(string id, int days, decimal amount, string description = "Compra débito LOJA AZUL") => Tx(id, BankA, days, -amount, "CARTAO", description, "Shopping");
        Pluggy.TransactionsByAccount[BankA] = [Buy("a1", 9, 10m), Buy("a2", 8, 12m, "Compra débito LOJA AZUL 01/07"), Buy("own", 7, 11m), Tx("pix", BankA, 6, -40m, "PIX", "PIX ENVIADO MARIA", "Transfer - PIX")];
        var market = await CreateCategoryAsync(c, "Mercado", "Expense");
        var gifts = await CreateCategoryAsync(c, "Presentes", "Expense");
        await LinkBankAsync(c);
        await SyncAsync(c);
        await RunAsync(c);
        var url = $"{Integration(c.Workspace)}/classification-review";
        async Task<JsonElement> ReviewAsync() => await JsonOf(await Send(c.Client, HttpMethod.Get, $"{url}?kind=category", c.Session));

        var group = Assert.Single((await ReviewAsync()).GetProperty("groups").EnumerateArray());
        Assert.Equal((3, true), (group.GetProperty("count").GetInt32(), group.GetProperty("canLearnMerchant").GetBoolean()));
        var postingIds = group.GetProperty("postingIds").EnumerateArray().Select(id => id.GetGuid()).ToArray();
        Assert.Equal(HttpStatusCode.OK, (await PostAsync(c, $"{url}/batch", new { postingIds, categoryId = market, previewAmount = "33.00", learnMerchant = true })).StatusCode);

        // A exceção do usuário fica como está: ensinar não a sobrescreve.
        Guid own;
        await using (var db = Db())
            own = (await (from p in db.PluggyPostings join i in db.PluggyImportedTransactions on p.ImportedTransactionId equals i.Id where p.WorkspaceId == c.Workspace && i.PluggyTransactionId == "own" select p.FinancialTransactionId).SingleAsync())!.Value;
        var recategorized = await Send(c.Client, HttpMethod.Put, $"/api/financial-workspaces/{c.Workspace}/transactions/{own}/category", c.Session, new { categoryId = gifts });
        Assert.True(recategorized.IsSuccessStatusCode, recategorized.StatusCode.ToString());

        Pluggy.TransactionsByAccount[BankA].AddRange([Buy("next", 2, 13m), Buy("another-store", 2, 14m, "Compra débito LOJA VERDE"), Tx("pix2", BankA, 2, -41m, "PIX", "PIX ENVIADO LOJA AZUL", "Transfer - PIX")]);
        await SyncAsync(c);
        var synced = await CategoriesByImportedAsync(c.Workspace);
        Assert.Equal(("Mercado", PluggyCategorySource.Rule), synced["next"]);
        Assert.Equal(("Presentes", PluggyCategorySource.User), synced["own"]);
        Assert.Null(synced["another-store"].Item1);
        Assert.Null(synced["pix2"].Item1);
        var money = await MoneySnapshotAsync(c.Workspace);

        var rule = Assert.Single((await ReviewAsync()).GetProperty("learnedMerchantRules").EnumerateArray());
        Assert.True(rule.GetProperty("taught").GetBoolean());
        Assert.Equal(2, (await JsonOf(await PostAsync(c, $"{url}/learned/{rule.GetProperty("postingId").GetGuid()}/revoke"))).GetInt32());
        Assert.Empty((await ReviewAsync()).GetProperty("learnedMerchantRules").EnumerateArray());
        Assert.Equal(money, await MoneySnapshotAsync(c.Workspace));
        Pluggy.TransactionsByAccount[BankA].Add(Buy("after-disable", 1, 15m));
        await SyncAsync(c);
        await RunAsync(c);
        Assert.Null((await CategoriesByImportedAsync(c.Workspace))["after-disable"].Item1);
    }

    [Fact]
    public async Task ThreeEqualChoicesCategorizeTheNextPurchaseAndTheHabitStaysOffOnceDisabled()
    {
        var c = await ArrangeAsync("learn-habit", link: false);
        PluggyTransaction Buy(string id, int days, decimal amount) => Tx(id, BankA, days, -amount, "CARTAO", "Compra débito MERCEARIA DA ESQUINA", "Shopping");
        Pluggy.TransactionsByAccount[BankA] = [Buy("h1", 9, 10m), Buy("h2", 8, 12m)];
        var market = await CreateCategoryAsync(c, "Mercado", "Expense");
        await LinkBankAsync(c);
        await SyncAsync(c);
        await RunAsync(c);
        var url = $"{Integration(c.Workspace)}/classification-review";
        async Task<JsonElement> ReviewAsync() => await JsonOf(await Send(c.Client, HttpMethod.Get, $"{url}?kind=category", c.Session));
        var group = Assert.Single((await ReviewAsync()).GetProperty("groups").EnumerateArray());
        var postingIds = group.GetProperty("postingIds").EnumerateArray().Select(id => id.GetGuid()).ToArray();
        Assert.Equal(HttpStatusCode.OK, (await PostAsync(c, $"{url}/batch", new { postingIds, categoryId = market, previewAmount = "22.00" })).StatusCode);

        // Duas escolhas só sugerem: o movimento novo continua na fila, com a categoria preenchida para confirmação.
        Pluggy.TransactionsByAccount[BankA].Add(Buy("h3", 5, 13m));
        await SyncAsync(c);
        await RunAsync(c);
        Assert.Null((await CategoriesByImportedAsync(c.Workspace))["h3"].Item1);
        var item = Assert.Single((await ReviewAsync()).GetProperty("items").EnumerateArray());
        Assert.Equal(market, item.GetProperty("suggestedCategoryId").GetGuid());
        var confirmed = await Send(c.Client, HttpMethod.Put, $"/api/financial-workspaces/{c.Workspace}/transactions/{item.GetProperty("recordId").GetGuid()}/category", c.Session, new { categoryId = market });
        Assert.True(confirmed.IsSuccessStatusCode, confirmed.StatusCode.ToString());

        Pluggy.TransactionsByAccount[BankA].Add(Buy("h4", 3, 14m));
        await SyncAsync(c);
        Assert.Equal(("Mercado", PluggyCategorySource.Rule), (await CategoriesByImportedAsync(c.Workspace))["h4"]);
        await using (var db = Db())
            Assert.Equal("Você escolheu esta categoria em 3 de 3 movimentos iguais nesta conta", await db.PluggyPostings.Where(p => p.WorkspaceId == c.Workspace && p.CategoryMethodVersion == CategoryLearning.HabitMethod).Select(p => p.CategoryReason).SingleAsync());

        var rule = Assert.Single((await ReviewAsync()).GetProperty("learnedMerchantRules").EnumerateArray());
        Assert.Equal((false, 3, 3), (rule.GetProperty("taught").GetBoolean(), rule.GetProperty("matching").GetInt32(), rule.GetProperty("total").GetInt32()));
        Assert.Equal(3, (await JsonOf(await PostAsync(c, $"{url}/learned/{rule.GetProperty("postingId").GetGuid()}/revoke"))).GetInt32());
        Pluggy.TransactionsByAccount[BankA].Add(Buy("h5", 1, 15m));
        await SyncAsync(c);
        await RunAsync(c);
        var after = await CategoriesByImportedAsync(c.Workspace);
        Assert.Null(after["h5"].Item1);
        Assert.Equal(("Mercado", PluggyCategorySource.Rule), after["h4"]); // o que já foi gravado permanece
        Assert.Empty((await ReviewAsync()).GetProperty("learnedMerchantRules").EnumerateArray());
    }

    [Fact]
    public async Task CardMccSurvivesImportAndCategorizesBeforeAi()
    {
        var c = await ArrangeCardAsync("restaurant-mcc", billTotal: 0m, withBill: false);
        await CreateCategoryAsync(c, "Restaurantes", "Expense");
        Pluggy.TransactionsByAccount[CardA].Add(Tx("mcc-restaurant", CardA, 2, 42m, "PAGAMENTO", "Compra no cartão", "Mystery",
            new(null, null, null, null, null, "2222", "5812", null), "DEBIT"));
        await SyncAsync(c);

        Assert.Contains("42.00:Restaurantes", await PurchaseCategoriesAsync());
        await using var db = Db();
        var imported = await db.PluggyImportedTransactions.SingleAsync(t => t.WorkspaceId == c.Workspace && t.PluggyTransactionId == "mcc-restaurant");
        Assert.Equal("5812", imported.MerchantCategoryCode);
        var posting = await db.PluggyPostings.SingleAsync(p => p.ImportedTransactionId == imported.Id);
        Assert.Equal(FinancialExternalCategoryCatalog.CardMccMethod, posting.CategoryMethodVersion);
    }

    [Fact]
    public async Task CardPurchasesLeaveTheFallbackCategoryWhenThePluggyCategoryIsKnownAndKeepAmounts()
    {
        var c = await ArrangeCardAsync("t931-card", billTotal: 999m); // total diferente: a fatura continua aberta
        Assert.Equal(["50.00:Outros", "150.00:Outros"], await PurchaseCategoriesAsync());
        await CreateCategoryAsync(c, "Restaurantes", "Expense"); // a categorização só reconhece categoria local já existente

        var run = await RunAsync(c);

        Assert.Equal(["50.00:Outros", "150.00:Restaurantes"], await PurchaseCategoriesAsync()); // reconhecida muda; desconhecida mantém "Outros"; valores intactos
        Assert.Equal(1, run.GetProperty("pluggy").GetInt32());
    }

    /// <summary>Cria, para cada mês de vencimento de fatura, o orçamento com a meta "Todos os cartões" e soma o consumo, os registros de competência estimada e os itens.</summary>
    private async Task<(decimal Consumed, int Estimated, List<JsonElement> Items)> CardBudgetAsync(Ctx c)
    {
        List<DateOnly> dues;
        await using (var db = Db()) dues = await db.FinancialCreditCardInvoices.Where(i => i.WorkspaceId == c.Workspace).Select(i => i.DueDate).ToListAsync();
        var root = $"/api/financial-workspaces/{c.Workspace}/budgets";
        decimal consumed = 0m; var estimated = 0; var items = new List<JsonElement>();
        foreach (var competence in dues.Select(d => d.ToString("yyyy-MM")).Distinct())
        {
            var budget = await JsonOf(await Send(c.Client, HttpMethod.Post, root, c.Session, new { competence }));
            var budgetId = budget.GetProperty("id").GetGuid();
            var withTarget = await JsonOf(await Send(c.Client, HttpMethod.Post, $"{root}/{budgetId}/targets", c.Session, new { groupingType = "AllCards", plannedAmount = "1000.00" }));
            var targetId = withTarget.GetProperty("targets")[0].GetProperty("id").GetGuid();
            var execution = await JsonOf(await Send(c.Client, HttpMethod.Get, $"{root}/{budgetId}/execution", c.Session));
            var target = execution.GetProperty("targets").EnumerateArray().Single();
            consumed += decimal.Parse(target.GetProperty("consumed").GetString()!, System.Globalization.CultureInfo.InvariantCulture);
            estimated += target.GetProperty("coverage").GetProperty("estimatedCompetenceCount").GetInt32();
            var composition = await JsonOf(await Send(c.Client, HttpMethod.Get, $"{root}/{budgetId}/targets/{targetId}/composition", c.Session));
            items.AddRange(composition.GetProperty("items").EnumerateArray().Select(i => i.Clone()));
        }
        return (consumed, estimated, items);
    }

    [Fact]
    public async Task CardPurchasesWithTheBanksBillHaveAReliableCompetenceAndAreCountedInTheInvoiceDueMonth()
    {
        var c = await ArrangeCardAsync("r03-card-bill", billTotal: 999m);

        var (consumed, estimated, items) = await CardBudgetAsync(c);

        Assert.Equal((200m, 0, 2), (consumed, estimated, items.Count));
        Assert.All(items, item => Assert.True(item.GetProperty("competenceReliable").GetBoolean()));
    }

    [Fact]
    public async Task CardPurchasesWithoutTheBanksBillAreFlaggedAsEstimatedCompetenceInsteadOfSilentlyPlacedInTheCurrentMonth()
    {
        var c = await ArrangeCardAsync("r03-card-nobill", billTotal: 999m, withBill: false);

        var (consumed, estimated, items) = await CardBudgetAsync(c);

        // A compra entra pela competência do calendário configurado do cartão (mês de vencimento da fatura), nunca "no mês corrente" por omissão, e a meta avisa
        // que a cobertura é incompleta; os registros afetados são identificáveis na composição.
        Assert.Equal((200m, 2, 2), (consumed, estimated, items.Count));
        Assert.All(items, item => Assert.False(item.GetProperty("competenceReliable").GetBoolean()));
        Assert.All(items, item => Assert.False(string.IsNullOrEmpty(item.GetProperty("invoiceCompetence").GetString())));
    }

    [Fact]
    public async Task PurchasesOfAnInvoiceClosedByTheBankStayEditableSoTheirCategoryCanBeApplied()
    {
        var c = await ArrangeCardAsync("t931-card-closed", billTotal: 200m, seedCatalog: true); // o banco informou o fechamento (total 200); as compras somam 200
        await using (var db = Db()) Assert.Equal(1, await db.FinancialCreditCardInvoices.CountAsync(i => i.InstitutionClosedAt != null && i.OfficialVersion == 0));

        await RunAsync(c);

        Assert.Equal(["50.00:Outros", "150.00:Restaurantes"], await PurchaseCategoriesAsync());
    }

    [Fact]
    public async Task PurchasesOfAnOfficiallyClosedInvoiceAreImmutableAndSkippedWithoutFailing()
    {
        var c = await ArrangeCardAsync("t931-card-official", billTotal: 999m);
        // Fatura oficial (consolidada por extrato com documento) torna as compras imutáveis no banco; a categorização as ignora sem falhar.
        await using (var db = Db())
        {
            var invoice = await db.FinancialCreditCardInvoices.SingleAsync(i => i.InstitutionClosedAt != null);
            invoice.CloseOfficial(1, 200m, DateTimeOffset.UtcNow);
            db.FinancialCreditCardInvoiceConsolidations.Add(FinancialCreditCardInvoiceConsolidation.Create(invoice.WorkspaceId, invoice.CreditCardId, invoice.Id, null,
                new string('a', 64), new string('b', 64), new string('c', 64), "{}", 1, 200m, await db.Users.Select(u => u.Id).FirstAsync(), DateTimeOffset.UtcNow));
            await db.SaveChangesAsync();
        }

        await RunAsync(c);

        Assert.Equal(["50.00:Outros", "150.00:Outros"], await PurchaseCategoriesAsync());
    }

    // ---- IA: confirmação, fallback, falhas -----------------------------------------------------------------------------------

    [Fact]
    public async Task UsingAiRequiresExplicitConfirmationAndNeverCallsTheModelWithout()
    {
        var c = await ArrangeAsync("t931-confirm");
        await SyncAsync(c);
        Ai.Available = true;

        var response = await PostAsync(c, $"{Integration(c.Workspace)}/categorization/run", new { useAi = true });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, Ai.Calls);
    }

    [Fact]
    public async Task AiIsOnlyTheFallbackAndSendsNothingPersonalOrFinancialAboutTheLocallyDecidedItems()
    {
        var c = await ArrangeAsync("t931-ai", seedCatalog: true);
        await SyncAsync(c);
        await CreateCategoryAsync(c, "Lazer", "Expense");
        Ai.Available = true;
        Ai.Responder = FakeFinancialClassificationModel.Always("Lazer");

        var run = await RunAsync(c, new { useAi = true, confirmExternal = true });

        var categories = await CategoriesByImportedAsync(c.Workspace);
        Assert.Equal(("Lazer", PluggyCategorySource.AI), categories["unk"]);
        Assert.Equal(PluggyCategorySource.Pluggy, categories["g1"].Source); // a IA não toca o que a Pluggy/regras já decidiram
        Assert.Equal((null, PluggyCategorySource.None), categories["pix"]); // nome de pessoa: nunca enviado
        var sent = Ai.Requests.SelectMany(r => r.Items).ToList();
        Assert.Single(sent);
        Assert.DoesNotContain(sent, i => i.Text.Contains("MARIA", StringComparison.OrdinalIgnoreCase) || i.Text.Contains("PIX", StringComparison.OrdinalIgnoreCase));
        Assert.Equal((1, 1), (run.GetProperty("ai").GetInt32(), run.GetProperty("aiItemsSent").GetInt32()));
        Assert.True(run.GetProperty("inputTokens").GetInt32() > 0 && run.GetProperty("estimatedCostUsd").GetDecimal() > 0m);
        Assert.Equal("fake-model", run.GetProperty("model").GetString());

        var calls = Ai.Calls;
        await RunAsync(c, new { useAi = true, confirmExternal = true });
        Assert.Equal(calls, Ai.Calls); // idempotente: nada novo é reenviado
    }

    [Fact]
    public async Task AnAiSuggestionOfANewCategoryIsNotARegistrationAndTheMovementStaysInReviewWithoutCreatingAnything()
    {
        var c = await ArrangeAsync("t931-ai-suggest");
        await SyncAsync(c);
        Ai.Available = true;
        Ai.Responder = FakeFinancialClassificationModel.Suggest("Entretenimento");
        await using var before = Db();
        var categoriesBefore = await before.FinancialCategories.CountAsync(x => x.WorkspaceId == c.Workspace);

        var run = await RunAsync(c, new { useAi = true, confirmExternal = true });

        var categories = await CategoriesByImportedAsync(c.Workspace);
        Assert.Equal((null, PluggyCategorySource.None), categories["unk"]);
        Assert.Equal((0, 1), (run.GetProperty("ai").GetInt32(), run.GetProperty("aiItemsSent").GetInt32()));
        await using var db = Db();
        // Só a etapa do catálogo da Pluggy (inequívoco, determinístico) pode ter criado categorias canônicas; nenhuma nasce da sugestão da IA.
        var categoriesAfter = await db.FinancialCategories.CountAsync(x => x.WorkspaceId == c.Workspace);
        Assert.Equal(categoriesBefore + run.GetProperty("categoriesCreated").GetInt32(), categoriesAfter);
        Assert.Equal(0, await db.FinancialCategories.CountAsync(x => x.WorkspaceId == c.Workspace && x.Name == "Entretenimento"));
        var posting = await (from p in db.PluggyPostings join i in db.PluggyImportedTransactions on p.ImportedTransactionId equals i.Id where i.PluggyTransactionId == "unk" select p).AsNoTracking().SingleAsync();
        Assert.StartsWith("ai:", posting.CategoryMethodVersion);
        Assert.True(posting.CategoryNeedsReview);
        Assert.Contains("Entretenimento", posting.CategoryReason);

        var calls = Ai.Calls;
        await RunAsync(c, new { useAi = true, confirmExternal = true });
        Assert.Equal(calls, Ai.Calls); // idempotente: nada reenviado
        Assert.Equal(categoriesAfter, await db.FinancialCategories.CountAsync(x => x.WorkspaceId == c.Workspace));
    }

    [Fact]
    public async Task AProviderFailureKeepsLocalResultsDoesNotBreakTheSyncAndCanBeRetriedLater()
    {
        var c = await ArrangeAsync("t931-ai-fail", seedCatalog: true);
        await SyncAsync(c);
        await CreateCategoryAsync(c, "Lazer", "Expense");
        Ai.Available = true;
        Ai.Failure = new FinancialClassificationModelException("ProviderAuthenticationFailed", false);

        var failed = await RunAsync(c, new { useAi = true, confirmExternal = true });

        var categories = await CategoriesByImportedAsync(c.Workspace);
        Assert.Equal(PluggyCategorySource.Pluggy, categories["g1"].Source); // etapa local preservada
        Assert.Equal((null, PluggyCategorySource.None), categories["unk"]);
        Assert.Equal("ProviderAuthenticationFailed", failed.GetProperty("aiFailure").GetString());
        await SyncAsync(c); // a sincronização segue funcionando

        Ai.Failure = null;
        Ai.Responder = FakeFinancialClassificationModel.Always("Lazer");
        await RunAsync(c, new { useAi = true, confirmExternal = true });
        Assert.Equal(("Lazer", PluggyCategorySource.AI), (await CategoriesByImportedAsync(c.Workspace))["unk"]);
    }

    [Fact]
    public async Task MissingCredentialMeansLocalOnlyAndAnExplicitUnavailableMarker()
    {
        var c = await ArrangeAsync("t931-ai-off", seedCatalog: true);
        await SyncAsync(c);
        Ai.Available = false;

        var run = await RunAsync(c, new { useAi = true, confirmExternal = true });

        Assert.Equal(0, Ai.Calls);
        Assert.Equal("AiUnavailable", run.GetProperty("aiStoppedBecause").GetString());
        Assert.Equal(PluggyCategorySource.Pluggy, (await CategoriesByImportedAsync(c.Workspace))["g1"].Source); // a etapa local continua funcionando
        var overview = await JsonOf(await Send(c.Client, HttpMethod.Get, $"{Integration(c.Workspace)}/categorization", c.Session));
        Assert.False(overview.GetProperty("ai").GetProperty("available").GetBoolean());
    }

    [Fact]
    public async Task ACategoryFromAnotherWorkspaceOrOfTheWrongTypeIsNeverApplied()
    {
        var c = await ArrangeAsync("t931-isolation");
        await SyncAsync(c);
        var otherSession = await SignInAsync("t931-isolation-other");
        var other = new Ctx(otherSession, (await CreateWorkspaceAsync(otherSession)).Id, c.Client, Guid.Empty);
        var foreignCategory = await CreateCategoryAsync(other, "Alheia", "Expense");
        var incomeCategory = await CreateCategoryAsync(c, "Receita qualquer", "Income");
        await using var db = Db();
        var posting = await (from p in db.PluggyPostings join i in db.PluggyImportedTransactions on p.ImportedTransactionId equals i.Id
                             where p.WorkspaceId == c.Workspace && i.PluggyTransactionId == "g1" select p).AsNoTracking().SingleAsync();
        var repository = new PluggyCategorizationRepository(db);
        var now = DateTimeOffset.UtcNow;
        var ownerId = await db.FinancialWorkspaces.AsNoTracking().Where(w => w.Id == c.Workspace).Select(w => w.OwnerUserId).SingleAsync();

        var applied = await repository.ApplyAsync(c.Workspace, ownerId, [
            new(posting.Id, foreignCategory, null, null, PluggyCategorySource.AI, "ai:test", "x", false, null),
            new(posting.Id, incomeCategory, null, null, PluggyCategorySource.AI, "ai:test", "x", false, null),
        ], now, default);

        Assert.Equal((0, 2), (applied.Applied, applied.SkippedChanged));
        Assert.Null((await CategoriesByImportedAsync(c.Workspace))["g1"].Category);
    }

    [Fact]
    public async Task OnlyTheWorkspaceOwnerCanRunOrReadTheCategorization()
    {
        var c = await ArrangeAsync("t931-owner");
        var stranger = await SignInAsync("t931-stranger");

        var run = await Send(c.Client, HttpMethod.Post, $"{Integration(c.Workspace)}/categorization/run", stranger, new { });
        var overview = await Send(c.Client, HttpMethod.Get, $"{Integration(c.Workspace)}/categorization", stranger);
        var unknownField = await PostAsync(c, $"{Integration(c.Workspace)}/categorization/run", new { workspaceId = Guid.NewGuid() });

        Assert.Equal(HttpStatusCode.NotFound, run.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, overview.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, unknownField.StatusCode);
        Assert.Equal(0, Ai.Calls);
    }
}
