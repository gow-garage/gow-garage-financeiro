// =============================================================================
// Financeiro — contas a receber da oficina (GOW-GARAGE.md §4).
//
//   GET  /api/recebimentos?status=&mes=2026-12&pagina=1&tamanho=20
//   GET  /api/recebimentos/{id}
//   POST /api/recebimentos                      lançamento manual ou vindo do orçamento
//   POST /api/recebimentos/{id}/pagar           { "formaPagamento": "pix" }
//   GET  /api/resumo?mes=2026-12                recebido, pendente e vencido no mês
//   POST /api/recebimentos/do-orcamento/{id}    busca o orçamento no módulo Orçamentos (extra)
//
// Regras:
// - No banco, status é só 'pendente' ou 'pago'. "Vencido" é calculado na hora:
//   pendente com vencimento antes de hoje (fuso de São Paulo). O campo "situacao"
//   do JSON já traz pendente | vencido | pago.
// - Um orçamento gera no máximo UM recebimento: o POST com um orcamentoId que já
//   foi lançado devolve o lançamento existente (200) em vez de duplicar. Assim o
//   módulo Orçamentos pode tentar de novo sem medo.
// - Gravar exige papel admin ou grupo (o "convidado" só lê).
// =============================================================================
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Api.Plataforma;
using Dapper;
using Npgsql;

namespace Api.Financeiro;

public sealed class Recebimento
{
    public int Id { get; set; }
    public int? OrcamentoId { get; set; }
    public string? Cliente { get; set; }
    public string? Descricao { get; set; }
    public decimal Valor { get; set; }
    public DateOnly? Vencimento { get; set; }
    public string Status { get; set; } = "pendente";
    /// <summary>pendente | vencido | pago (vencido = pendente com vencimento antes de hoje)</summary>
    public string Situacao { get; set; } = "pendente";
    public string? FormaPagamento { get; set; }
    public DateTime? PagoEm { get; set; }
    public DateTime CriadoEm { get; set; }
}

public sealed record NovoRecebimento(
    int? OrcamentoId, string? Cliente, string? Descricao, decimal? Valor, DateOnly? Vencimento);

public sealed record Pagamento(string? FormaPagamento);

public sealed record Resumo(
    string Mes,
    decimal Recebido, int QtdRecebidos,
    decimal Pendente, int QtdPendentes,
    decimal Vencido, int QtdVencidos);

public sealed record ListaPaginada<T>(IEnumerable<T> Itens, int Pagina, int Tamanho, int Total);

public static partial class RecebimentosEndpoints
{
    public static readonly string[] FormasPagamento =
        ["pix", "dinheiro", "cartao_debito", "cartao_credito", "boleto", "transferencia"];

    // "Hoje" e "agora" no fuso da oficina (o pod e o Postgres rodam em UTC)
    private const string Hoje = "(now() at time zone 'America/Sao_Paulo')::date";

    private const string Colunas = $"""
        id, orcamento_id, cliente, descricao, valor, vencimento, status,
        case when status = 'pago' then 'pago'
             when vencimento < {Hoje} then 'vencido'
             else 'pendente' end as situacao,
        forma_pagamento, pago_em, criado_em
        """;

    [GeneratedRegex(@"^\d{4}-(0[1-9]|1[0-2])$")]
    private static partial Regex FormatoMes();

    public static void MapFinanceiro(this WebApplication app)
    {
        var api = app.MapGroup("/api").WithTags("Financeiro");

        api.MapGet("/recebimentos", Listar);
        api.MapGet("/recebimentos/{id:int}", Detalhar);
        api.MapPost("/recebimentos", Lancar).RequireAuthorization(p => p.RequireRole("admin", "grupo"));
        api.MapPost("/recebimentos/{id:int}/pagar", Pagar).RequireAuthorization(p => p.RequireRole("admin", "grupo"));
        api.MapPost("/recebimentos/do-orcamento/{orcamentoId:int}", LancarDoOrcamento)
            .RequireAuthorization(p => p.RequireRole("admin", "grupo"));
        api.MapGet("/resumo", ResumoDoMes);
    }

    // ---- GET /api/recebimentos ---------------------------------------------
    private static async Task<IResult> Listar(NpgsqlDataSource db,
        string? status, string? mes, int? pagina, int? tamanho)
    {
        var erros = new Dictionary<string, string[]>();
        var p = pagina ?? 1;
        var t = tamanho ?? 20;
        if (p < 1) erros["pagina"] = ["começa em 1"];
        if (t < 1 || t > 100) erros["tamanho"] = ["entre 1 e 100"];
        if (status is not null and not ("pendente" or "vencido" or "pago"))
            erros["status"] = ["pendente, vencido ou pago"];
        if (!LerMes(mes, out var inicio, out var fim)) erros["mes"] = ["formato AAAA-MM"];
        if (erros.Count > 0) return Results.ValidationProblem(erros);

        var filtro = new List<string>();
        if (status == "pago") filtro.Add("status = 'pago'");
        if (status == "pendente") filtro.Add($"status = 'pendente' and (vencimento is null or vencimento >= {Hoje})");
        if (status == "vencido") filtro.Add($"status = 'pendente' and vencimento < {Hoje}");
        if (mes is not null) filtro.Add("vencimento >= @inicio and vencimento < @fim");
        var where = filtro.Count > 0 ? "where " + string.Join(" and ", filtro) : "";

        var args = new { inicio, fim, tamanho = t, offset = (p - 1) * t };
        await using var conexao = await db.OpenConnectionAsync();
        var itens = await conexao.QueryAsync<Recebimento>(
            $"select {Colunas} from recebimentos {where} " +
            "order by vencimento nulls last, id limit @tamanho offset @offset", args);
        var total = await conexao.ExecuteScalarAsync<int>($"select count(*) from recebimentos {where}", args);

        return Results.Ok(new ListaPaginada<Recebimento>(itens, p, t, total));
    }

    // ---- GET /api/recebimentos/{id} ----------------------------------------
    private static async Task<IResult> Detalhar(int id, NpgsqlDataSource db)
    {
        await using var conexao = await db.OpenConnectionAsync();
        var r = await Buscar(conexao, id);
        return r is null ? NaoEncontrado(id) : Results.Ok(r);
    }

    // ---- POST /api/recebimentos --------------------------------------------
    private static async Task<IResult> Lancar(NovoRecebimento novo, NpgsqlDataSource db, ILogger<Program> log)
    {
        var erros = new Dictionary<string, string[]>();
        if (string.IsNullOrWhiteSpace(novo.Cliente)) erros["cliente"] = ["obrigatório"];
        if (novo.Valor is null or <= 0) erros["valor"] = ["maior que zero"];
        else if (novo.Valor >= 10_000_000_000m || decimal.Round(novo.Valor.Value, 2) != novo.Valor)
            erros["valor"] = ["até 2 casas decimais e menor que 10 bilhões"];
        if (novo.OrcamentoId is <= 0) erros["orcamentoId"] = ["inválido"];
        if (erros.Count > 0) return Results.ValidationProblem(erros);

        await using var conexao = await db.OpenConnectionAsync();
        await using var tx = await conexao.BeginTransactionAsync();

        if (novo.OrcamentoId is int orcamentoId)
        {
            // Trava por orçamento: duas réplicas recebendo o mesmo POST ao mesmo tempo
            // não geram dois lançamentos.
            await conexao.ExecuteAsync("select pg_advisory_xact_lock(4, @orcamentoId)", new { orcamentoId }, tx);
            var existente = await conexao.QuerySingleOrDefaultAsync<Recebimento>(
                $"select {Colunas} from recebimentos where orcamento_id = @orcamentoId order by id limit 1",
                new { orcamentoId }, tx);
            if (existente is not null)
            {
                await tx.CommitAsync();
                log.LogInformation("Orçamento {OrcamentoId} já lançado no recebimento {RecebimentoId}",
                    orcamentoId, existente.Id);
                return Results.Ok(existente);
            }
        }

        var id = await conexao.ExecuteScalarAsync<int>(
            $"""
            insert into recebimentos (orcamento_id, cliente, descricao, valor, vencimento, status)
            values (@OrcamentoId, @Cliente, @Descricao, @Valor, coalesce(@Vencimento, {Hoje}), 'pendente')
            returning id
            """,
            new
            {
                novo.OrcamentoId,
                Cliente = novo.Cliente!.Trim(),
                Descricao = string.IsNullOrWhiteSpace(novo.Descricao) ? null : novo.Descricao.Trim(),
                novo.Valor,
                novo.Vencimento,
            }, tx);
        var criado = (await Buscar(conexao, id, tx))!;
        await tx.CommitAsync();

        log.LogInformation("Recebimento {RecebimentoId} lançado: {Valor} de {Cliente} (orçamento {OrcamentoId})",
            id, criado.Valor, criado.Cliente, criado.OrcamentoId);
        return Results.Created($"/api/recebimentos/{id}", criado);
    }

    // ---- POST /api/recebimentos/{id}/pagar ---------------------------------
    private static async Task<IResult> Pagar(int id, Pagamento pagamento, NpgsqlDataSource db, ILogger<Program> log)
    {
        var forma = pagamento.FormaPagamento?.Trim().ToLowerInvariant();
        if (forma is null || !FormasPagamento.Contains(forma))
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["formaPagamento"] = [string.Join(", ", FormasPagamento)],
            });

        await using var conexao = await db.OpenConnectionAsync();
        // Só muda se ainda estiver pendente: duas baixas simultâneas não passam as duas.
        var pago = await conexao.QuerySingleOrDefaultAsync<int?>(
            """
            update recebimentos set status = 'pago', forma_pagamento = @forma, pago_em = now()
            where id = @id and status = 'pendente'
            returning id
            """, new { id, forma });

        if (pago is null)
        {
            var atual = await Buscar(conexao, id);
            if (atual is null) return NaoEncontrado(id);
            log.LogWarning("Recebimento {RecebimentoId} já estava pago", id);
            return Results.Problem(
                title: $"Recebimento {id} já foi pago",
                detail: $"Pago em {atual.PagoEm:dd/MM/yyyy HH:mm} (UTC) via {atual.FormaPagamento}.",
                statusCode: StatusCodes.Status409Conflict);
        }

        var r = (await Buscar(conexao, id))!;
        log.LogInformation("Recebimento {RecebimentoId} pago via {FormaPagamento}: {Valor}", id, forma, r.Valor);
        return Results.Ok(r);
    }

    // ---- GET /api/resumo ----------------------------------------------------
    // Mês padrão = mês atual. Recebido conta pelo dia do pagamento (pago_em);
    // pendente e vencido contam pelo vencimento dentro do mês.
    private static async Task<IResult> ResumoDoMes(NpgsqlDataSource db, string? mes)
    {
        mes ??= DateTime.UtcNow.AddHours(-3).ToString("yyyy-MM", CultureInfo.InvariantCulture);
        if (!LerMes(mes, out var inicio, out var fim))
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["mes"] = ["formato AAAA-MM"] });

        await using var conexao = await db.OpenConnectionAsync();
        var r = await conexao.QuerySingleAsync(
            $"""
            select
              coalesce(sum(valor) filter (where status = 'pago'
                and (pago_em at time zone 'America/Sao_Paulo')::date >= @inicio
                and (pago_em at time zone 'America/Sao_Paulo')::date < @fim), 0) as recebido,
              count(*) filter (where status = 'pago'
                and (pago_em at time zone 'America/Sao_Paulo')::date >= @inicio
                and (pago_em at time zone 'America/Sao_Paulo')::date < @fim)::int as qtd_recebidos,
              coalesce(sum(valor) filter (where status = 'pendente'
                and vencimento >= @inicio and vencimento < @fim and vencimento >= {Hoje}), 0) as pendente,
              count(*) filter (where status = 'pendente'
                and vencimento >= @inicio and vencimento < @fim and vencimento >= {Hoje})::int as qtd_pendentes,
              coalesce(sum(valor) filter (where status = 'pendente'
                and vencimento >= @inicio and vencimento < @fim and vencimento < {Hoje}), 0) as vencido,
              count(*) filter (where status = 'pendente'
                and vencimento >= @inicio and vencimento < @fim and vencimento < {Hoje})::int as qtd_vencidos
            from recebimentos
            """, new { inicio, fim });

        return Results.Ok(new Resumo(mes,
            (decimal)r.recebido, (int)r.qtd_recebidos,
            (decimal)r.pendente, (int)r.qtd_pendentes,
            (decimal)r.vencido, (int)r.qtd_vencidos));
    }

    // ---- POST /api/recebimentos/do-orcamento/{orcamentoId} (integração, extra) ---
    // Busca o orçamento no módulo Orçamentos e lança o total. Se Orçamentos estiver
    // fora, responde 503 com aviso para lançar à mão — o Financeiro segue de pé.
    private static async Task<IResult> LancarDoOrcamento(int orcamentoId, OutrosModulos outros,
        NpgsqlDataSource db, ILogger<Program> log)
    {
        var r = await outros.GetAsync<JsonElement>("orcamentos", $"api/orcamentos/{orcamentoId}");
        if (!r.Ok)
        {
            if (r.Status == StatusCodes.Status404NotFound)
                return Results.Problem(title: $"Orçamento {orcamentoId} não existe",
                    statusCode: StatusCodes.Status404NotFound);
            return Results.Problem(
                title: "Orçamentos fora do ar — lance o recebimento à mão",
                detail: r.Aviso, statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        var o = r.Dados;
        var status = Texto(o, "status");
        if (status is "rascunho" or "recusado")
            return Results.Problem(
                title: $"Orçamento {orcamentoId} está '{status}' — só orçamento aprovado vira recebimento",
                statusCode: StatusCodes.Status409Conflict);

        var cliente = Texto(o, "clienteNome") ?? Texto(o, "cliente");
        var total = Numero(o, "total");
        if (cliente is null || total is null or <= 0)
        {
            log.LogWarning("Orçamento {OrcamentoId} veio sem cliente ou total: {Resposta}", orcamentoId, o.ToString());
            return Results.Problem(
                title: "Orçamentos respondeu num formato inesperado (sem clienteNome ou total)",
                statusCode: StatusCodes.Status502BadGateway);
        }

        var placa = Texto(o, "placa");
        var veiculo = Texto(o, "veiculo");
        var descricao = $"Orçamento #{orcamentoId}" +
            (placa is null ? "" : $" — {placa}") + (veiculo is null ? "" : $" ({veiculo})");

        return await Lancar(new NovoRecebimento(orcamentoId, cliente, descricao, decimal.Round(total.Value, 2), null),
            db, log);
    }

    // ---- apoio --------------------------------------------------------------
    private static Task<Recebimento?> Buscar(NpgsqlConnection conexao, int id, NpgsqlTransaction? tx = null) =>
        conexao.QuerySingleOrDefaultAsync<Recebimento>(
            $"select {Colunas} from recebimentos where id = @id", new { id }, tx);

    private static IResult NaoEncontrado(int id) =>
        Results.Problem(title: $"Recebimento {id} não existe", statusCode: StatusCodes.Status404NotFound);

    private static bool LerMes(string? mes, out DateOnly inicio, out DateOnly fim)
    {
        inicio = fim = default;
        if (mes is null) return true;
        if (!FormatoMes().IsMatch(mes)) return false;
        inicio = DateOnly.ParseExact(mes + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture);
        fim = inicio.AddMonths(1);
        return true;
    }

    private static string? Texto(JsonElement o, string campo) =>
        o.ValueKind == JsonValueKind.Object && o.TryGetProperty(campo, out var v) && v.ValueKind == JsonValueKind.String
            && !string.IsNullOrWhiteSpace(v.GetString()) ? v.GetString() : null;

    private static decimal? Numero(JsonElement o, string campo) =>
        o.ValueKind == JsonValueKind.Object && o.TryGetProperty(campo, out var v) && v.ValueKind == JsonValueKind.Number
            && v.TryGetDecimal(out var d) ? d : null;
}
