namespace Saldo360.Infrastructure.Persistence.Migrations;

/// <summary>
/// FINUX-59: a trava da fatura oficial passa a aceitar UMA alteração, e só durante a fusão de categorias do mesmo orçamento: a troca da categoria. A linha é comparada por inteiro,
/// então valor, data, fatura, situação e descrição continuam imutáveis. O restante da função é o de <see cref="OfficialInvoiceGuards"/>, sem mudança.
/// </summary>
internal static class OfficialInvoiceCategoryException
{
    private const string Allowance = """
            IF TG_OP = 'UPDATE' AND current_setting('saldo360.category_merge', true) = OLD.workspace_id::text
               AND to_jsonb(OLD) - 'category_id' - 'official_category_id' = to_jsonb(NEW) - 'category_id' - 'official_category_id' THEN
                RETURN NEW;
            END IF;

        """;

    internal static readonly string Up = Function(Allowance);
    internal static readonly string Down = Function("");

    private static string Function(string allowance) => $$"""
        CREATE OR REPLACE FUNCTION saldo360_official_component_guard() RETURNS trigger LANGUAGE plpgsql AS $guard$
        DECLARE r jsonb; w uuid; invoice uuid; version integer; candidate uuid;
        BEGIN
        {{allowance}}    FOR r IN SELECT to_jsonb(OLD) WHERE TG_OP <> 'INSERT' UNION ALL SELECT to_jsonb(NEW) WHERE TG_OP <> 'DELETE' LOOP
                w := (r->>'workspace_id')::uuid;
                IF current_setting('saldo360.resetting_workspace', true) = w::text THEN CONTINUE; END IF;
                IF TG_TABLE_NAME = 'financial_credit_card_purchases' THEN
                    FOR candidate IN SELECT DISTINCT i.invoice_id FROM financial_credit_card_installments i WHERE i.workspace_id=w AND i.purchase_id=(r->>'id')::uuid AND i.invoice_id IS NOT NULL LOOP
                        SELECT official_version INTO version FROM financial_credit_card_invoices WHERE workspace_id=w AND id=candidate FOR UPDATE;
                        IF version > 0 AND current_setting('saldo360.official_invoice', true) IS DISTINCT FROM candidate::text THEN RAISE EXCEPTION 'OFFICIAL_INVOICE_IMMUTABLE' USING ERRCODE='23514'; END IF;
                    END LOOP;
                ELSE
                    invoice := (r->>'invoice_id')::uuid;
                    IF invoice IS NULL AND TG_TABLE_NAME = 'financial_credit_card_imported_installments' THEN
                        SELECT id INTO invoice FROM financial_credit_card_invoices WHERE workspace_id=w AND credit_card_id=(r->>'credit_card_id')::uuid AND competence=left(r->>'competence',7);
                    END IF;
                    SELECT official_version INTO version FROM financial_credit_card_invoices WHERE workspace_id=w AND id=invoice FOR UPDATE;
                    IF version > 0 AND current_setting('saldo360.official_invoice', true) IS DISTINCT FROM invoice::text THEN
                        RAISE EXCEPTION 'OFFICIAL_INVOICE_IMMUTABLE' USING ERRCODE='23514';
                    END IF;
                END IF;
            END LOOP;
            IF TG_OP = 'DELETE' THEN RETURN OLD; ELSE RETURN NEW; END IF;
        END $guard$;
        """;
}
