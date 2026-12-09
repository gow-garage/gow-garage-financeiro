import './token-dev.js' // primeiro: token de dev (só no npm run dev)
import { api, usuario } from 'gow-garage-ui'
import './estilo.css'

// Chamadas SEMPRE relativas: api('api/...') vira /financeiro/api/... no cluster
// e /api/... no npm run dev (proxy para a API local). O token vai junto.
const $ = (id) => document.getElementById(id)

const TAMANHO = 20
const FORMAS = {
  pix: 'Pix',
  dinheiro: 'Dinheiro',
  cartao_debito: 'Cartão de débito',
  cartao_credito: 'Cartão de crédito',
  boleto: 'Boleto',
  transferencia: 'Transferência',
}

const estado = { pagina: 1, total: 0, recebimento: null }

// convidado (plateia) só lê: some com os botões de gravar
const podeGravar = ['admin', 'grupo'].includes(usuario()?.role)

// ---- formatação -------------------------------------------------------------
const reais = new Intl.NumberFormat('pt-BR', { style: 'currency', currency: 'BRL' })
const dinheiro = (v) => reais.format(Number(v ?? 0))
const data = (iso) => (iso ? iso.slice(0, 10).split('-').reverse().join('/') : '—')
const esc = (t) =>
  String(t ?? '').replace(/[&<>"']/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' })[c])

function mesAtual() {
  const d = new Date()
  return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}`
}

// ErroApi -> texto legível (inclui os erros de validação do ProblemDetails)
function mensagem(erro) {
  const erros = erro?.dados?.errors
  if (erros && typeof erros === 'object') {
    return Object.entries(erros)
      .map(([campo, msgs]) => `${campo}: ${[].concat(msgs).join(', ')}`)
      .join(' · ')
  }
  const d = erro?.dados
  return [erro?.message, d && typeof d === 'object' && d.detail].filter(Boolean).join(' — ')
}

const alerta = (el, texto, tipo = 'erro') =>
  (el.innerHTML = texto ? `<div class="gg-alerta gg-alerta-${tipo}">${esc(texto)}</div>` : '')

// ---- resumo -----------------------------------------------------------------
async function carregarResumo() {
  const mes = $('mes').value || mesAtual()
  try {
    const r = await api(`api/resumo?mes=${mes}`)
    $('res-recebido').textContent = dinheiro(r.recebido)
    $('res-pendente').textContent = dinheiro(r.pendente)
    $('res-vencido').textContent = dinheiro(r.vencido)
    $('res-recebido-qtd').textContent = `${r.qtdRecebidos} pagamento(s) no mês`
    $('res-pendente-qtd').textContent = `${r.qtdPendentes} a vencer no mês`
    $('res-vencido-qtd').textContent = `${r.qtdVencidos} vencido(s) no mês`
  } catch (erro) {
    alerta($('aviso'), `Erro ao carregar o resumo: ${mensagem(erro)}`)
  }
}

// ---- lista ------------------------------------------------------------------
async function carregarLista() {
  const p = new URLSearchParams({ pagina: estado.pagina, tamanho: TAMANHO })
  if ($('filtro-status').value) p.set('status', $('filtro-status').value)
  if ($('filtro-periodo').value === 'mes') p.set('mes', $('mes').value || mesAtual())

  try {
    const r = await api(`api/recebimentos?${p}`)
    estado.total = r.total
    $('linhas').innerHTML = r.itens.length
      ? r.itens.map(linha).join('')
      : '<tr><td colspan="7" class="gg-vazio">Nenhum lançamento.</td></tr>'
    const paginas = Math.max(1, Math.ceil(r.total / TAMANHO))
    $('pag-info').textContent = `${r.total} lançamento(s) · página ${r.pagina} de ${paginas}`
    $('pag-ant').disabled = r.pagina <= 1
    $('pag-prox').disabled = r.pagina >= paginas
  } catch (erro) {
    $('linhas').innerHTML = ''
    alerta($('aviso'), `Erro ao carregar os lançamentos: ${mensagem(erro)}`)
  }
}

function linha(r) {
  const pago = r.situacao === 'pago'
  const detalhe = pago ? `<br><small class="gg-texto-suave">${esc(FORMAS[r.formaPagamento] ?? r.formaPagamento)} em ${data(r.pagoEm)}</small>` : ''
  const orcamento = r.orcamentoId ? `<br><small class="gg-texto-suave">orçamento #${r.orcamentoId}</small>` : ''
  const botao =
    !pago && podeGravar
      ? `<button type="button" class="gg-btn gg-btn-primario gg-btn-pequeno" data-receber="${r.id}">Receber</button>`
      : ''
  return `<tr>
    <td>${r.id}</td>
    <td>${esc(r.cliente)}</td>
    <td>${esc(r.descricao ?? '')}${orcamento}</td>
    <td>${data(r.vencimento)}</td>
    <td class="gg-num gg-dinheiro">${dinheiro(r.valor)}</td>
    <td><span class="gg-badge gg-badge-${r.situacao}">${r.situacao}</span>${detalhe}</td>
    <td>${botao}</td>
  </tr>`
}

async function recarregar() {
  alerta($('aviso'), '')
  await Promise.all([carregarResumo(), carregarLista()])
}

// ---- novo lançamento ----------------------------------------------------------
const formNovo = $('form-novo')

$('btn-novo').addEventListener('click', () => {
  formNovo.reset()
  alerta($('novo-erro'), '')
  $('dlg-novo').showModal()
})

formNovo.addEventListener('submit', async (ev) => {
  ev.preventDefault()
  const f = new FormData(formNovo)
  const corpo = {
    cliente: f.get('cliente').trim(),
    descricao: f.get('descricao').trim() || null,
    valor: f.get('valor') ? Number(f.get('valor')) : null,
    vencimento: f.get('vencimento') || null,
    orcamentoId: f.get('orcamentoId') ? Number(f.get('orcamentoId')) : null,
  }
  try {
    const r = await api('api/recebimentos', { method: 'POST', body: corpo })
    $('dlg-novo').close()
    alerta($('aviso'), `Lançamento #${r.id} salvo.`, 'ok')
    await Promise.all([carregarResumo(), carregarLista()])
  } catch (erro) {
    alerta($('novo-erro'), mensagem(erro))
  }
})

// Integração: busca cliente e total no módulo Orçamentos e lança direto
$('btn-do-orcamento').addEventListener('click', async () => {
  const id = Number(new FormData(formNovo).get('orcamentoId'))
  if (!id) return alerta($('novo-erro'), 'Informe o nº do orçamento.')
  try {
    const r = await api(`api/recebimentos/do-orcamento/${id}`, { method: 'POST' })
    $('dlg-novo').close()
    alerta($('aviso'), `Orçamento #${id} lançado como #${r.id} (${dinheiro(r.valor)}).`, 'ok')
    await Promise.all([carregarResumo(), carregarLista()])
  } catch (erro) {
    alerta($('novo-erro'), mensagem(erro))
  }
})

// ---- receber ------------------------------------------------------------------
$('linhas').addEventListener('click', async (ev) => {
  const id = ev.target.closest('[data-receber]')?.dataset.receber
  if (!id) return
  try {
    estado.recebimento = await api(`api/recebimentos/${id}`)
  } catch (erro) {
    return alerta($('aviso'), mensagem(erro))
  }
  const r = estado.recebimento
  $('pagar-desc').innerHTML = `#${r.id} · <strong>${esc(r.cliente)}</strong> · ${dinheiro(r.valor)} · vence ${data(r.vencimento)}`
  alerta($('pagar-erro'), '')
  $('dlg-pagar').showModal()
})

$('form-pagar').addEventListener('submit', async (ev) => {
  ev.preventDefault()
  const formaPagamento = new FormData(ev.target).get('formaPagamento')
  try {
    await api(`api/recebimentos/${estado.recebimento.id}/pagar`, { method: 'POST', body: { formaPagamento } })
    $('dlg-pagar').close()
    alerta($('aviso'), `Recebimento #${estado.recebimento.id} baixado.`, 'ok')
    await Promise.all([carregarResumo(), carregarLista()])
  } catch (erro) {
    alerta($('pagar-erro'), mensagem(erro))
    if (erro.status === 409) carregarLista()
  }
})

// ---- ligações -----------------------------------------------------------------
document.querySelectorAll('[data-fechar]').forEach((b) =>
  b.addEventListener('click', () => b.closest('dialog').close())
)
$('mes').value = mesAtual()
$('mes').addEventListener('change', () => {
  estado.pagina = 1
  recarregar()
})
$('filtro-status').addEventListener('change', () => {
  estado.pagina = 1
  carregarLista()
})
$('filtro-periodo').addEventListener('change', () => {
  estado.pagina = 1
  carregarLista()
})
$('pag-ant').addEventListener('click', () => {
  estado.pagina--
  carregarLista()
})
$('pag-prox').addEventListener('click', () => {
  estado.pagina++
  carregarLista()
})
if (!podeGravar) $('btn-novo').hidden = true

recarregar()
