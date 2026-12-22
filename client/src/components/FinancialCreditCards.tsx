import { useEffect, useRef, useState, type FormEvent } from 'react'
import { Tag } from './ui/Tag'
import { Tabs, TabPanel, type Choice } from './ui/Tabs'
import { isBankAccount, listAccounts, type FinancialAccount } from '../api/accounts'
import { listCategories, type FinancialCategory } from '../api/categories'
import { formatMonthYear, startOfMonth, todayInSaoPaulo } from '../dates'
import { formatBrlDecimal, formatDate, parseAmount } from '../money'
import {
  archiveCreditCard, cancelPayment, cancelPurchase, changePurchaseNature, createCreditCard, createPayment, getCardPortfolio, getCreditCardLimit,
  getCreditCardProjection, invoiceKey, invoiceStatusText, isProjectedInvoice, limitSourceLabels, UNAVAILABLE, listCreditCards, listInvoices, listPayments, listPurchases, updateCreditCard,
  type CardPortfolio, type CreditCardInput, type CreditCardInvoice, type CreditCardLimit, type CreditCardPurchase, type FinancialCreditCard, type InvoicePayment,
} from '../api/creditCards'
import { CreditCardPurchaseForm } from './CreditCardPurchaseForm'
import { expenseNatureLabels, expenseNatures, type ExpenseNature } from '../api/expenseNature'
import { categoryPath } from '../categoryTree'
import { ExpenseNatureBadge } from './ExpenseNatureField'
import { CardKnownCommitments } from './CardKnownCommitments'
import { CardInstallments } from './CardInstallments'
import { CardOverview } from './CardOverview'
import { CardPlanning } from './CardPlanning'
import { PluggyAccountLinkForm } from './PluggyAccountLinkForm'
import { isPluggyIntegrationAvailable } from '../api/pluggyIntegration'
import { normalizeRequestError, toUserMessage } from '../api/apiErrors'
import { FieldError, OperationalError } from './OperationalFeedback'
import { FormTitle } from './ui/FormTitle'

const errorMessage = (error: unknown) => error instanceof Error ? error.message : 'Erro desconhecido.'
const firstError = (errors: Record<string, string[]>) => Object.values(errors).flat()[0] ?? 'Verifique os dados informados.'
const shiftMonth = (month: string, offset: number) => { const [year, value] = month.split('-').map(Number); const date = new Date(Date.UTC(year, value - 1 + offset, 1)); return `${date.getUTCFullYear()}-${String(date.getUTCMonth() + 1).padStart(2, '0')}` }

type CardView = 'cards' | 'overview' | 'planning'
const cardViews: readonly Choice<CardView>[] = [['cards', 'Cartões'], ['overview', 'Resumo'], ['planning', 'Planejamento']]

export function FinancialCreditCardsPage({ workspaceId, refreshKey = 0, onChanged }: { workspaceId: string; refreshKey?: number; onChanged?: () => void }) {
  const [view, setView] = useState<CardView>('cards')
  const [cards, setCards] = useState<FinancialCreditCard[]>([]); const [selected, setSelected] = useState<FinancialCreditCard | null>(null)
  const [accounts, setAccounts] = useState<FinancialAccount[]>([]); const [categories, setCategories] = useState<FinancialCategory[]>([])
  const [month, setMonth] = useState(() => startOfMonth(todayInSaoPaulo()).slice(0, 7)); const [error, setError] = useState<string | null>(null); const [showForm, setShowForm] = useState(false)
  const load = () => { setError(null); const controller = new AbortController(); Promise.all([listCreditCards(workspaceId, true, controller.signal), listAccounts(workspaceId, true, controller.signal), listCategories(workspaceId, true, controller.signal)]).then(([loaded, accountList, categoryList]) => { setCards(loaded); setAccounts(accountList); setCategories(categoryList); setSelected((current) => current ? loaded.find((card) => card.id === current.id) ?? null : loaded.find((card) => !card.isArchived) ?? loaded[0] ?? null) }).catch((failure) => { if (!controller.signal.aborted) setError(errorMessage(failure)) }); return () => controller.abort() }
  const [portfolioResult, setPortfolioResult] = useState<{ key: string; data: CardPortfolio | null; error: string | null } | null>(null)
  const [generation, setGeneration] = useState(0)
  useEffect(load, [workspaceId, refreshKey, generation])
  const refresh = () => { setGeneration(g => g + 1); onChanged?.() }
  const portfolioKey = `${workspaceId}|${month}|${generation}|${refreshKey}`
  const portfolio = portfolioResult?.key === portfolioKey ? portfolioResult.data : null
  const portfolioError = portfolioResult?.key === portfolioKey ? portfolioResult.error : null
  useEffect(() => { const controller = new AbortController(); getCardPortfolio(workspaceId, month, controller.signal).then(data => { if (!controller.signal.aborted) setPortfolioResult({ key: portfolioKey, data, error: null }) }).catch(e => { if (!controller.signal.aborted) setPortfolioResult({ key: portfolioKey, data: null, error: errorMessage(e) }) }); return () => controller.abort() }, [workspaceId, month, generation, refreshKey, portfolioKey])
  return <div className="credit-cards">
    <Tabs label="Seção de cartões" idPrefix="credit-cards" items={cardViews} value={view} onChange={setView} />
    <TabPanel idPrefix="credit-cards" value={view}>
    {view === 'overview' ? <CardOverview workspaceId={workspaceId} refreshKey={refreshKey} onOpenCard={id => { const card = cards.find(c => c.id === id); if (card) setSelected(card); setView('cards') }} /> : view === 'planning' ? <CardPlanning workspaceId={workspaceId} refreshKey={refreshKey} /> : <>
    <div className="credit-cards__heading"><MonthPicker month={month} onChange={setMonth} /><button type="button" className="button--primary" onClick={() => setShowForm(true)}>Novo cartão</button></div>
    {error && <p className="status status--down" role="alert">{error}</p>}
    {showForm && <NewCardForm workspaceId={workspaceId} accounts={accounts} onDone={() => { setShowForm(false); refresh() }} onCancel={() => setShowForm(false)} />}
    {portfolioError && <p role="alert">Resumo indisponível: {portfolioError}</p>}
    {portfolio && <><dl className="credit-card-limit" aria-label="Resumo dos cartões"><div><dt>Faturas do mês</dt><dd>{formatBrlDecimal(portfolio.periodInvoiceTotal ?? portfolio.invoiceTotal)}</dd></div><div><dt>Falta pagar</dt><dd>{portfolio.periodOutstandingTotal ? formatBrlDecimal(portfolio.periodOutstandingTotal) : "Indisponível"}</dd></div><div><dt>Pago</dt><dd>{portfolio.periodPaidTotal ? formatBrlDecimal(portfolio.periodPaidTotal) : "Indisponível"}</dd></div><div><dt>Limite disponível</dt><dd>{optionalMoney(portfolio.availableLimit)}</dd></div></dl>{portfolio.periodUnlinkedTotal !== '0.00' && <p className="meta">{portfolio.periodUnlinkedTotal ? `“Falta pagar” inclui ${formatBrlDecimal(portfolio.periodUnlinkedTotal)} em compras ainda sem fatura.` : 'Não foi possível saber se há compras ainda sem fatura.'}</p>}</>}
    {cards.length === 0 && !showForm && <p className="meta">Nenhum cartão cadastrado.</p>}
    {cards.length > 0 && <div className="credit-cards__layout"><aside className="credit-card-list" aria-label="Meus cartões">{cards.map((card) => <button key={card.id} type="button" className={selected?.id === card.id ? 'credit-card-list__item credit-card-list__item--active' : 'credit-card-list__item'} onClick={() => setSelected(card)}><strong>{card.name}</strong><small>{card.issuer}{card.lastFourDigits ? ` · •••• ${card.lastFourDigits}` : ''}{card.origin === 'Pluggy' ? '' : ' · Manual'}</small>{portfolio?.cards?.filter(s => s.cardId === card.id).map(s => <CardUsage key={s.cardId} usage={s} name={card.name} />)}{card.isArchived && <small>Arquivado</small>}</button>)}</aside>{selected && <CardDetails key={`${workspaceId}|${selected.id}|${month}|${generation}|${refreshKey}`} workspaceId={workspaceId} cards={cards} card={selected} month={month} accounts={accounts} categories={categories} onCardSelected={id => setSelected(cards.find(c => c.id === id) ?? null)} onChanged={refresh} />}</div>}
  </>}
    </TabPanel>
  </div>
}

/**
 * Novo cartão: manual, ou a partir de um cartão da Pluggy (como nas contas). A origem Pluggy só aparece com a integração habilitada; escolhe o cartão devolvido pelo banco, preenche
 * nome, fechamento, vencimento e limite com o que a Pluggy informa (editáveis), exige a conta pagadora e só cria o vínculo ao confirmar.
 */
function NewCardForm({ workspaceId, accounts, onDone, onCancel }: { workspaceId: string; accounts: FinancialAccount[]; onDone: () => void; onCancel: () => void }) {
  const [integrationAvailable, setIntegrationAvailable] = useState(false)
  const [origin, setOrigin] = useState<'Manual' | 'Pluggy'>('Manual')
  useEffect(() => {
    const controller = new AbortController()
    isPluggyIntegrationAvailable(workspaceId, controller.signal).then(available => { if (!controller.signal.aborted) setIntegrationAvailable(available) }).catch(() => undefined)
    return () => controller.abort()
  }, [workspaceId])
  return <>
    {integrationAvailable && <fieldset className="form">
      <legend>Origem do cartão</legend>
      <label className="checkbox"><input type="radio" name="card-origin" checked={origin === 'Manual'} onChange={() => setOrigin('Manual')} /> Manual — informar os dados do cartão</label>
      <label className="checkbox"><input type="radio" name="card-origin" checked={origin === 'Pluggy'} onChange={() => setOrigin('Pluggy')} /> Pluggy — usar um cartão identificado pelo banco e preencher os dados</label>
    </fieldset>}
    {origin === 'Pluggy'
      ? <PluggyAccountLinkForm workspaceId={workspaceId} manualAccounts={[]} only="Card" onLinked={onDone} onCancel={onCancel} />
      : <CardForm workspaceId={workspaceId} accounts={accounts} onDone={onDone} onCancel={onCancel} />}
  </>
}

function CardForm({ workspaceId, accounts, card, onDone, onCancel }: { workspaceId: string; accounts: FinancialAccount[]; card?: FinancialCreditCard; onDone: () => void; onCancel: () => void }) {
  const [name, setName] = useState(card?.name ?? ''); const [issuer, setIssuer] = useState(card?.issuer ?? ''); const [lastFourDigits, setLastFourDigits] = useState(card?.lastFourDigits ?? ''); const [limit, setLimit] = useState(card?.creditLimit.replace('.', ',') ?? ''); const [closing, setClosing] = useState(String(card?.closingDay ?? 1)); const [due, setDue] = useState(String(card?.dueDay ?? 10)); const [account, setAccount] = useState(card?.defaultPaymentAccountId ?? ''); const [error, setError] = useState<string | null>(null); const [busy, setBusy] = useState(false)
  const submit = async (event: FormEvent) => { event.preventDefault(); const amount = parseAmount(limit, 'O limite'); if (amount.kind !== 'ok') return setError(amount.kind === 'invalid' ? amount.message : 'Informe o limite.'); if (lastFourDigits && !/^\d{4}$/.test(lastFourDigits)) return setError('Os últimos quatro dígitos devem conter exatamente 4 algarismos.'); setBusy(true); setError(null); const input: CreditCardInput = { name, issuer, lastFourDigits: lastFourDigits || null, holderUserId: card?.holderUserId ?? null, creditLimit: amount.text, closingDay: Number.parseInt(closing, 10), dueDay: Number.parseInt(due, 10), defaultPaymentAccountId: account || null }; try { const result = card ? await updateCreditCard(workspaceId, card.id, input) : await createCreditCard(workspaceId, input); if (result.ok) onDone(); else setError(firstError(result.errors)) } catch (failure) { setError(errorMessage(failure)) } finally { setBusy(false) } }
  return <form className="form credit-card-form" onSubmit={submit}><FormTitle>{card ? 'Editar cartão' : 'Novo cartão'}</FormTitle><label>Nome<input value={name} onChange={(event) => setName(event.target.value)} required /></label><label>Emissor<input value={issuer} onChange={(event) => setIssuer(event.target.value)} required /></label><label>Últimos quatro dígitos (opcional)<input inputMode="numeric" maxLength={4} value={lastFourDigits} onChange={(event) => setLastFourDigits(event.target.value)} placeholder="1234" /></label><label>Limite<input inputMode="decimal" value={limit} onChange={(event) => setLimit(event.target.value)} required /></label><div className="form-row"><label>Fechamento<input type="number" min="1" max="31" value={closing} onChange={(event) => setClosing(event.target.value)} /></label><label>Vencimento<input type="number" min="1" max="31" value={due} onChange={(event) => setDue(event.target.value)} /></label></div><label>Conta bancária de pagamento padrão<select value={account} onChange={(event) => setAccount(event.target.value)}><option value="">Selecionar depois</option>{accounts.filter((item) => item.isActive && isBankAccount(item)).map((item) => <option key={item.id} value={item.id}>{item.name} ({item.financialScope}){item.isPrimary ? ' — principal' : ''}</option>)}</select><small className="meta">Só conta bancária ativa. É uma preferência: não registra pagamento nem altera os já feitos; uma conta PF pode pagar cartão PJ.</small></label>{error && <p className="field-error" role="alert">{error}</p>}<div className="form__actions"><button className="button--primary" disabled={busy}>{busy ? 'Salvando…' : 'Salvar'}</button><button type="button" onClick={onCancel}>Cancelar</button></div></form>
}

function CardDetails({ workspaceId, cards, card, month, accounts, categories, onCardSelected, onChanged }: { workspaceId: string; cards: FinancialCreditCard[]; card: FinancialCreditCard; month: string; accounts: FinancialAccount[]; categories: FinancialCategory[]; onCardSelected: (id: string) => void; onChanged: () => void }) {
  const [invoices, setInvoices] = useState<CreditCardInvoice[]>([]); const [purchases, setPurchases] = useState<CreditCardPurchase[]>([]); const [limit, setLimit] = useState<CreditCardLimit | null>(null); const [projection, setProjection] = useState<CreditCardInvoice[]>([]); const [payments, setPayments] = useState<InvoicePayment[]>([]); const [invoice, setInvoice] = useState<CreditCardInvoice | null>(null); const [edit, setEdit] = useState(false); const [showPurchase, setShowPurchase] = useState(false); const [showPayment, setShowPayment] = useState(false); const [editingPurchase, setEditingPurchase] = useState<CreditCardPurchase | undefined>(); const [purchaseCompetence, setPurchaseCompetence] = useState<string | undefined>(); const [error, setError] = useState<string | null>(null)
  useEffect(() => { const controller = new AbortController(); setError(null); Promise.all([listInvoices(workspaceId, card.id, month, month, controller.signal), listPurchases(workspaceId, card.id, controller.signal), getCreditCardLimit(workspaceId, card.id, controller.signal), getCreditCardProjection(workspaceId, card.id, month, 6, controller.signal)]).then(([loadedInvoices, loadedPurchases, loadedLimit, loadedProjection]) => { setInvoices(loadedInvoices); setPurchases(loadedPurchases); setLimit(loadedLimit); setProjection(loadedProjection) }).catch((failure) => { if (!controller.signal.aborted) setError(errorMessage(failure)) }); return () => controller.abort() }, [workspaceId, card.id, month])
  const reload = () => onChanged()
  const archive = async () => { if (!window.confirm('Arquivar este cartão? O histórico permanecerá disponível.')) return; try { await archiveCreditCard(workspaceId, card.id); reload() } catch (failure) { setError(errorMessage(failure)) } }
  const changeCardPurchaseNature = async (id: string, nature: ExpenseNature) => { try { const result = await changePurchaseNature(workspaceId, card.id, id, nature); if (!result.ok) setError(Object.values(result.errors).flat()[0] ?? 'Não foi possível alterar o tipo de despesa.'); reload() } catch (failure) { setError(errorMessage(failure)) } }
  const cancelCardPurchase = async (id: string) => { if (!window.confirm('Cancelar esta compra?')) return; try { await cancelPurchase(workspaceId, card.id, id); reload() } catch (failure) { setError(errorMessage(failure)) } }
  const cancelInvoicePayment = async (paymentId: string) => { try { await cancelPayment(workspaceId, card.id, invoice!.id!, paymentId) } catch (failure) { if (normalizeRequestError(failure).resultUncertain) { try { const loaded = await listPayments(workspaceId, card.id, invoice!.id!); setPayments(loaded); if (loaded.some((payment) => payment.id === paymentId && payment.status === 'Cancelled')) { reload(); return } } catch { /* Sem confirmação por leitura, mantém o resultado incerto. */ } } setError(errorMessage(failure)); return } reload() }
  return <section className="credit-card-details"><div className="credit-card-details__heading"><div><h2>{card.name} {card.scope && <Tag>Cartão {card.scope}</Tag>} {card.isArchived && <Tag>Arquivado</Tag>}</h2><p className="meta">{card.issuer}{card.lastFourDigits ? ` · •••• ${card.lastFourDigits}` : ''} · fechamento dia {card.closingDay} · vencimento dia {card.dueDay} · pagadora padrão: {payerLabel(card, accounts)}</p></div>{!card.isArchived && <div className="form__actions"><button type="button" onClick={() => setEdit(true)}>Editar</button><button type="button" onClick={archive}>Arquivar</button></div>}</div>{error && <p className="status status--down" role="alert">{error}</p>}{edit && <CardForm workspaceId={workspaceId} accounts={accounts} card={card} onDone={() => { setEdit(false); reload() }} onCancel={() => setEdit(false)} />}<LimitPanel limit={limit} />
    <section><h3>Fatura de {formatMonthYear(`${month}-01`)}</h3>{invoices.length === 0 ? <p className="meta">Nenhuma fatura no período. O limite pode estar comprometido por parcelas futuras ou compras ainda sem fatura.</p> : invoices.map((item) => <InvoiceCard key={invoiceKey(item)} invoice={item} onSelect={() => { setInvoice(item); setPayments([]); if (item.id !== null) void listPayments(workspaceId, card.id, item.id).then(setPayments).catch((failure) => setError(errorMessage(failure))) }} />)}</section>
    {invoice && <InvoiceDetails invoice={invoice} payments={payments} onEditPurchase={id => { const p = purchases.find(p => p.id === id); if (p) { setEditingPurchase(p); setPurchaseCompetence(undefined); setShowPurchase(true) } }} accounts={accounts} canPay={!card.isArchived} onClose={() => setInvoice(null)} onPay={() => setShowPayment(true)} onAdd={() => { setEditingPurchase(undefined); setPurchaseCompetence(invoice.competence); setShowPurchase(true) }} onCancelPayment={cancelInvoicePayment} />}{showPayment && invoice && invoice.id !== null && <PaymentForm workspaceId={workspaceId} cardId={card.id} invoiceId={invoice.id} invoice={invoice} accounts={accounts} onDone={() => { setShowPayment(false); reload() }} onCancel={() => setShowPayment(false)} />}
    <details><summary>Compras originais — consulta e edição (não são cobranças mensais)</summary><section><div className="section-heading"><h3>Compras</h3>{!card.isArchived && <button type="button" onClick={() => { setEditingPurchase(undefined); setPurchaseCompetence(undefined); setShowPurchase(true) }}>Nova compra</button>}</div>{purchases.length === 0 ? <p className="meta">Nenhuma compra cadastrada.</p> : purchases.map((purchase) => <PurchaseRow key={purchase.id} purchase={purchase} categories={categories} onChangeNature={(nature) => changeCardPurchaseNature(purchase.id, nature)} onEdit={() => { setEditingPurchase(purchase); setPurchaseCompetence(undefined); setShowPurchase(true) }} onCancel={() => cancelCardPurchase(purchase.id)} />)}</section></details>{showPurchase && <CreditCardPurchaseForm key={editingPurchase?.id ?? `new-${purchaseCompetence ?? ''}`} workspaceId={workspaceId} cards={cards} cardId={card.id} purchase={editingPurchase} competence={purchaseCompetence} categories={categories} onDone={id => { setShowPurchase(false); onCardSelected(id); reload() }} onCancel={() => setShowPurchase(false)} />}
    <CardKnownCommitments workspaceId={workspaceId} cardId={card.id} month={month} />
    <CardInstallments workspaceId={workspaceId} cardId={card.id} />
    <details><summary>Faturas dos próximos seis meses</summary><section><h3>Registradas e estimadas</h3>{projection.map((item) => <div className="projection-row" key={invoiceKey(item)}><span>{formatMonthYear(`${item.competence}-01`)} · vencimento {formatDate(item.dueDate)}{item.provisional && ' · estimada'}</span><strong>{formatBrlDecimal(item.totalAmount)}</strong></div>)}</section></details>
  </section>
}

const optionalMoney = (value: string | null) => value === null ? UNAVAILABLE : formatBrlDecimal(value)
const hasAmount = (value?: string) => value !== undefined && value !== '0.00'

/** Mês das faturas: um só controle para o resumo, a lista e o detalhe. */
function MonthPicker({ month, onChange }: { month: string; onChange: (month: string) => void }) {
  const current = startOfMonth(todayInSaoPaulo()).slice(0, 7)
  return <div className="credit-cards__month">
    <button type="button" aria-label="Mês anterior" onClick={() => onChange(shiftMonth(month, -1))}>←</button>
    <input type="month" aria-label="Mês das faturas" value={month} onChange={e => { if (e.target.value) onChange(e.target.value) }} />
    <button type="button" aria-label="Próximo mês" onClick={() => onChange(shiftMonth(month, 1))}>→</button>
    {month !== current && <button type="button" onClick={() => onChange(current)}>Mês atual</button>}
  </div>
}

/** Fatura do mês e limite de um cartão na lista; os demais números ficam no detalhe. */
function CardUsage({ usage, name }: { usage: CardPortfolio['cards'][number]; name: string }) {
  return <span className="credit-card-list__usage">
    <span><strong>Fatura {formatBrlDecimal(usage.invoiceTotal)}{usage.invoices?.some(i => i.provisional) && ' (estimada)'}</strong></span>
    <small>{usage.invoices?.map(i => `${invoiceStatusText(i)} · vence ${formatDate(i.dueDate)}`).join(' / ') || 'Sem fatura neste mês'}</small>
    <small>Falta pagar {formatBrlDecimal(usage.outstandingPeriodAmount)}</small>
    <small>Limite disponível {optionalMoney(usage.availableLimit)}</small>
    {usage.utilizationPercentage !== null && <progress aria-label={`Utilização do limite de ${name}`} max="100" value={Number(usage.utilizationPercentage)} />}
    {usage.unlinkedKnownCount > 0 && <small>{usage.unlinkedKnownCount} {usage.unlinkedKnownCount === 1 ? 'parcela' : 'parcelas'} sem fatura · {formatBrlDecimal(usage.unlinkedKnownAmount)} no limite</small>}
  </span>
}

function LimitPanel({ limit }: { limit: CreditCardLimit | null }) { if (!limit) return <p className="meta">Carregando limite…</p>; return <dl className="credit-card-limit"><div><dt>Limite</dt><dd>{formatBrlDecimal(limit.creditLimit)}</dd></div><div><dt>Utilizado</dt><dd>{optionalMoney(limit.usedLimit)}</dd></div><div><dt>Disponível</dt><dd className={limit.availableLimit?.startsWith('-') ? 'danger' : undefined}>{optionalMoney(limit.availableLimit)}{limit.source && limit.availableLimit !== null && <small> ({limitSourceLabels[limit.source]})</small>}</dd></div>{limit.overLimitAmount !== '0.00' && <div><dt>Excedido</dt><dd className="danger">{formatBrlDecimal(limit.overLimitAmount)}</dd></div>}</dl> }
function InvoiceCard({ invoice, onSelect }: { invoice: CreditCardInvoice; onSelect: () => void }) { return <button type="button" className="invoice-card" onClick={onSelect}><span><strong>{formatMonthYear(`${invoice.competence}-01`)}</strong><small>{invoice.status === 'Closed' ? 'Fechada pelo banco' : isProjectedInvoice(invoice) ? 'Estimada, ainda sem registro' : 'Aberta, o valor ainda pode mudar'} · vence {formatDate(invoice.dueDate)}</small></span><span><strong>{formatBrlDecimal(invoice.totalAmount)}</strong><small>{invoiceStatusText(invoice)} · falta pagar {formatBrlDecimal(invoice.remainingAmount)}</small></span></button> }
function InvoiceDetails({ invoice, payments, onEditPurchase, accounts, canPay, onClose, onPay, onAdd, onCancelPayment }: { invoice: CreditCardInvoice; payments: InvoicePayment[]; onEditPurchase: (id: string) => void; accounts: FinancialAccount[]; canPay: boolean; onClose: () => void; onPay: () => void; onAdd: () => void; onCancelPayment: (id: string) => Promise<void> }) { return <div className="invoice-details"><button type="button" className="button--link" onClick={onClose}>← Fechar detalhes</button><h3>Fatura de {formatMonthYear(`${invoice.competence}-01`)}</h3>{canPay && invoice.status === 'Open' && !isProjectedInvoice(invoice) && <button type="button" onClick={onAdd}>Adicionar lançamento</button>}<p>{formatDate(invoice.cycleStartDate)} a {formatDate(invoice.closingDate)} · vencimento {formatDate(invoice.dueDate)}</p><div className="invoice-totals"><span>Total <b>{formatBrlDecimal(invoice.totalAmount)}</b></span><span>Pago <b>{formatBrlDecimal(invoice.paidAmount)}</b></span>{hasAmount(invoice.creditedAmount) && <span>Abatido por estornos <b>{formatBrlDecimal(invoice.creditedAmount!)}</b></span>}<span>Falta pagar <b>{formatBrlDecimal(invoice.remainingAmount)}</b></span></div>{isProjectedInvoice(invoice) ? <p className="meta">Esta fatura ainda não foi registrada. Já conhecido: {formatBrlDecimal(invoice.knownAmount ?? '0.00')}; o restante é estimativa, a mesma da Agenda.</p> : invoice.registeredAmount && invoice.registeredAmount !== invoice.totalAmount && <p className="meta">Itens registrados abaixo: {formatBrlDecimal(invoice.registeredAmount)}. {invoice.provisional ? 'O total inclui compras pendentes e estimativas até o fechamento.' : 'Vale o total informado pelo banco.'}</p>}<ul>{invoice.installments.map((item) => <li key={item.installmentId}>{item.purchaseId === "00000000-0000-0000-0000-000000000000" ? "Parcela importada" : "Parcela de compra registrada"} — {item.purchaseDescription} · parcela {item.installmentNumber ?? '?'}/{item.installmentCount ?? '?'} · {formatBrlDecimal(item.amount)}{canPay && invoice.status === "Open" && invoice.paidAmount === "0.00" && item.purchaseId !== "00000000-0000-0000-0000-000000000000" && <button type="button" onClick={() => onEditPurchase(item.purchaseId)}>Editar compra</button>}</li>)}</ul>{invoice.status === 'Closed' && canPay && invoice.remainingAmount !== '0.00' && <button type="button" className="button--primary" onClick={onPay}>Registrar pagamento</button>}{!isProjectedInvoice(invoice) && <><h4>Pagamentos</h4>{payments.length === 0 && <p className="meta">Nenhum pagamento.</p>}</>}{payments.map((payment) => <div className="payment-row" key={payment.id}><span>{formatDate(payment.paymentDate)} · {formatBrlDecimal(payment.amount)} · {accounts.find((account) => account.id === payment.financialAccountId)?.name ?? 'Conta'}</span>{payment.status !== 'Cancelled' && <button type="button" onClick={() => { if (window.confirm(`Cancelar o pagamento de ${formatBrlDecimal(payment.amount)} realizado em ${formatDate(payment.paymentDate)}? O saldo da conta será restaurado e a fatura voltará a ter esse valor devido.`)) void onCancelPayment(payment.id) }}>Cancelar pagamento</button>}</div>)}</div> }
function PurchaseRow({ purchase, categories, onChangeNature, onEdit, onCancel }: { purchase: CreditCardPurchase; categories: FinancialCategory[]; onChangeNature: (nature: ExpenseNature) => Promise<void>; onEdit: () => void; onCancel: () => Promise<void> }) { const category = categories.find((item) => item.id === purchase.categoryId); return <div className="purchase-row"><span><strong>{purchase.description}</strong><small>{formatDate(purchase.purchaseDate)} · {purchase.installmentCount}x · {purchase.status === 'Active' ? 'Ativa' : 'Cancelada'}</small><small>{category ? categoryPath(category) : 'Categoria'} · <ExpenseNatureBadge nature={purchase.expenseNature} /></small>{(purchase.previouslyPaidInstallments ?? 0) > 0 && <small>{purchase.previouslyPaidInstallments} parcelas históricas já pagas · primeira registrada {(purchase.previouslyPaidInstallments ?? 0) + 1}/{purchase.installmentCount}</small>}</span><span><small>Total original: {formatBrlDecimal(purchase.totalAmount)}</small>{purchase.status !== 'Cancelled' && <><label>Tipo de despesa<select aria-label={`Tipo de despesa de ${purchase.description}`} value={purchase.expenseNature ?? 'Undefined'} onChange={(event) => void onChangeNature(event.target.value as ExpenseNature)}>{expenseNatures.map((nature) => <option key={nature} value={nature}>{expenseNatureLabels[nature]}</option>)}</select></label><button type="button" onClick={onEdit}>Editar compra</button><button type="button" onClick={() => void onCancel()}>Cancelar</button></>}</span></div> }
function PaymentForm({ workspaceId, cardId, invoiceId, invoice, accounts, onDone, onCancel }: { workspaceId: string; cardId: string; invoiceId: string; invoice: CreditCardInvoice; accounts: FinancialAccount[]; onDone: () => void; onCancel: () => void }) {
  const [account, setAccount] = useState(''); const [date, setDate] = useState(todayInSaoPaulo()); const [amount, setAmount] = useState(invoice.remainingAmount.replace('.', ',')); const [error, setError] = useState<unknown>(null); const [errors, setErrors] = useState<Record<string, string[]>>({}); const [busy, setBusy] = useState(false); const operation = useRef({ id: crypto.randomUUID(), fingerprint: '' })
  const submit = async (event: FormEvent) => {
    event.preventDefault(); if (busy) return
    const parsed = parseAmount(amount, 'O pagamento'); const clientErrors: Record<string, string[]> = {}
    if (!account) clientErrors.financialAccountId = ['Escolha a conta de pagamento.']
    if (!date) clientErrors.paymentDate = ['Informe a data do pagamento.']
    if (parsed.kind !== 'ok') clientErrors.amount = [parsed.kind === 'invalid' ? parsed.message : 'Informe o valor do pagamento.']
    if (Object.keys(clientErrors).length > 0 || parsed.kind !== 'ok') { setErrors(clientErrors); return }
    const fingerprint = `${account}|${date}|${parsed.text}`
    if (operation.current.fingerprint && operation.current.fingerprint !== fingerprint) operation.current = { id: crypto.randomUUID(), fingerprint: '' }
    operation.current.fingerprint = fingerprint; setBusy(true); setError(null); setErrors({}); const currentOperationId = operation.current.id
    try {
      const result = await createPayment(workspaceId, cardId, invoiceId, { operationId: currentOperationId, financialAccountId: account, paymentDate: date, amount: parsed.text })
      if (result.ok) { operation.current = { id: crypto.randomUUID(), fingerprint: '' }; onDone() }
      else setErrors(result.errors)
    } catch (failure) {
      const normalized = normalizeRequestError(failure)
      if (normalized.resultUncertain) { try { const payments = await listPayments(workspaceId, cardId, invoiceId); if (payments.some((payment) => payment.operationId === currentOperationId)) { operation.current = { id: crypto.randomUUID(), fingerprint: '' }; onDone(); return } } catch { /* Mantém a identidade para uma consulta ou reenvio posterior. */ } }
      if (Object.keys(normalized.fieldErrors).length > 0) setErrors(normalized.fieldErrors); else setError(normalized)
    } finally { setBusy(false) }
  }
  return <form className="form inline-form" onSubmit={submit} aria-busy={busy}><FormTitle as="h3">Registrar pagamento</FormTitle><label htmlFor="payment-account">Conta de pagamento</label><select id="payment-account" value={account} onChange={(event) => setAccount(event.target.value)} required aria-invalid={Boolean(errors.financialAccountId)} aria-describedby={errors.financialAccountId ? 'payment-account-error' : undefined}><option value="">Selecione</option>{accounts.filter((item) => item.isActive).map((item) => <option key={item.id} value={item.id}>{item.name}</option>)}</select><FieldError id="payment-account-error" errors={errors.financialAccountId} /><label htmlFor="payment-date">Data do pagamento</label><input id="payment-date" type="date" value={date} onChange={(event) => setDate(event.target.value)} aria-invalid={Boolean(errors.paymentDate)} aria-describedby={errors.paymentDate ? 'payment-date-error' : undefined} /><FieldError id="payment-date-error" errors={errors.paymentDate} /><label htmlFor="payment-amount">Valor</label><input id="payment-amount" inputMode="decimal" value={amount} onChange={(event) => setAmount(event.target.value)} aria-invalid={Boolean(errors.amount)} aria-describedby={errors.amount ? 'payment-amount-error' : undefined} /><FieldError id="payment-amount-error" errors={errors.amount} />{error !== null && <OperationalError error={toUserMessage(error)} />}{errors.form && <OperationalError error={errors.form[0]} />}<div className="form__actions"><button className="button--primary" disabled={busy}>{busy ? 'Confirmando pagamento…' : 'Registrar pagamento'}</button><button type="button" onClick={onCancel} disabled={busy}>Voltar sem registrar</button></div></form>
}

function payerLabel(card: FinancialCreditCard, accounts: FinancialAccount[]): string {
  const payer = accounts.find((item) => item.id === card.defaultPaymentAccountId)
  return payer ? `${payer.name} (${payer.financialScope})` : 'não definida'
}
