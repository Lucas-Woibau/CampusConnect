using System.Globalization;
using CampusConnect.Models;
using CampusConnect.Services;
using iText.Kernel.Colors;
using iText.Kernel.Pdf;
using iText.Layout;
using iText.Layout.Borders;
using iText.Layout.Element;
using iText.Layout.Properties;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

[Authorize]
public class ReportController : Controller
{
    private readonly TripListService _tripListService;
    private readonly ApplicationDbContext _dbContext;

    public ReportController(TripListService tripListService, ApplicationDbContext dbContext)
    {
        _tripListService = tripListService;
        _dbContext = dbContext;
    }

    [HttpGet("/Report/CallPdf")]
    [Authorize(Roles = "admin,motorista")]
    [EnableRateLimiting("pdf-export")]
    public async Task<IActionResult> CallPdf(
        string? date,
        string? instituicao,
        string? cidade,
        string? rota,
        CancellationToken ct)
    {
        var (_, nowLocal, today, _) = _tripListService.GetClock();
        var targetDate = today;
        if (!string.IsNullOrWhiteSpace(date) && !TripListService.TryParseDate(date, out targetDate))
        {
            return BadRequest(new ApiErrorResponse
            {
                Code = "invalid_date",
                Message = "Data inválida."
            });
        }

        var callData = await _tripListService.GetCallDataAsync(targetDate, instituicao, cidade, rota, ct);
        if (callData.FilteredCounts.TotalVisible == 0)
        {
            return BadRequest(new ApiErrorResponse
            {
                Code = "empty_list",
                Message = "Nenhum aluno exibido para gerar o PDF."
            });
        }

        var summary = callData.TripSummary;
        var vehicleOrigin = summary.VehicleSource switch
        {
            "auto_locked" => $"confirmado às {callData.OutboundCutoffTime}",
            "manual" => "definido pelo admin",
            _ => "sugerido"
        };
        var vehicleText = summary.VehicleCapacity > 0
            ? $"{summary.VehicleLabel} ({vehicleOrigin}) | Ocupação na volta: {summary.ReturnCount}/{summary.VehicleCapacity}"
            : $"{summary.VehicleLabel} ({vehicleOrigin})";

        using var stream = new MemoryStream();
        using var pdfWriter = new PdfWriter(stream);
        using var pdfDocument = new PdfDocument(pdfWriter);
        var document = new Document(pdfDocument);

        document.Add(new Paragraph("Chamada")
            .SetFontSize(22)
            .SetBold()
            .SetTextAlignment(TextAlignment.CENTER)
            .SetMarginBottom(8)
            .SetBorderBottom(new SolidBorder(ColorConstants.BLACK, 1)));

        document.Add(new Paragraph(
                $"Data: {callData.DateLabel} | Saída: {callData.DepartureTime} | Retorno previsto: ~{callData.ReturnDepartureTime}")
            .SetFontSize(11)
            .SetBold()
            .SetTextAlignment(TextAlignment.CENTER)
            .SetMarginBottom(4));

        document.Add(new Paragraph($"Filtros: {callData.Filters.Description} | Confirmados nesta lista: {callData.FilteredCounts.TotalVisible}")
            .SetFontSize(10)
            .SetTextAlignment(TextAlignment.CENTER)
            .SetMarginBottom(4));

        document.Add(new Paragraph(
                $"Ida na viagem: {summary.OutboundCount} | Volta na viagem: {summary.ReturnCount} | Só volta na viagem: {summary.ReturnOnlyCount}")
            .SetFontSize(10)
            .SetTextAlignment(TextAlignment.CENTER)
            .SetMarginBottom(2));

        document.Add(new Paragraph(
                $"Veículo: {vehicleText} | Conferidos: {summary.OutboundCheckedCount}/{summary.OutboundCount} ida | {summary.ReturnCheckedCount}/{summary.ReturnCount} volta")
            .SetFontSize(10)
            .SetTextAlignment(TextAlignment.CENTER)
            .SetMarginBottom(14));

        var headerStyle = new Style()
            .SetBackgroundColor(ColorConstants.LIGHT_GRAY)
            .SetBold()
            .SetFontSize(9.5f)
            .SetPadding(4)
            .SetBorderBottom(new SolidBorder(ColorConstants.BLACK, 1));

        var cellStyle = new Style()
            .SetFontSize(9f)
            .SetPadding(4)
            .SetBorderBottom(new SolidBorder(ColorConstants.LIGHT_GRAY, 0.5f));

        // Grupo 1 — Só volta (sem carteirinha na ida), com borda esquerda de 3pt
        var returnOnlySection = new Div()
            .SetBorderLeft(new SolidBorder(ColorConstants.BLACK, 3))
            .SetPaddingLeft(8)
            .SetMarginBottom(16);

        returnOnlySection.Add(new Paragraph("Só volta")
            .SetFontSize(14)
            .SetBold()
            .SetMarginBottom(2));
        returnOnlySection.Add(new Paragraph("Sem carteirinha na ida")
            .SetFontSize(10)
            .SetItalic()
            .SetMarginBottom(6));

        if (callData.ReturnOnlyItems.Count > 0)
        {
            var table1 = new Table(new float[] { 2.6f, 1.8f, 1.4f, 1.6f, 1.2f, 1.2f })
                .SetWidth(UnitValue.CreatePercentValue(100));

            table1.AddHeaderCell(new Cell().Add(new Paragraph("Nome")).AddStyle(headerStyle));
            table1.AddHeaderCell(new Cell().Add(new Paragraph("Instituição")).AddStyle(headerStyle));
            table1.AddHeaderCell(new Cell().Add(new Paragraph("Cidade")).AddStyle(headerStyle));
            table1.AddHeaderCell(new Cell().Add(new Paragraph("Telefone")).AddStyle(headerStyle));
            table1.AddHeaderCell(new Cell().Add(new Paragraph("Modalidade")).AddStyle(headerStyle));
            table1.AddHeaderCell(new Cell().Add(new Paragraph("Volta")).AddStyle(headerStyle));

            foreach (var item in callData.ReturnOnlyItems)
            {
                var displayName = item.AddedAfterOutboundCutoff
                    ? $"{item.FullName} (após {callData.OutboundCutoffTime})"
                    : item.FullName;

                table1.AddCell(new Cell().Add(new Paragraph(displayName ?? "")).AddStyle(cellStyle));
                table1.AddCell(new Cell().Add(new Paragraph(item.Instituicao ?? "")).AddStyle(cellStyle));
                table1.AddCell(new Cell().Add(new Paragraph(item.Cidade ?? "")).AddStyle(cellStyle));
                table1.AddCell(new Cell().Add(new Paragraph(item.Telefone ?? "")).AddStyle(cellStyle));
                table1.AddCell(new Cell().Add(new Paragraph("Só volta")).AddStyle(cellStyle));
                table1.AddCell(new Cell().Add(new Paragraph(item.ReturnChecked ? "Conferido" : "Pendente")).AddStyle(cellStyle));
            }

            returnOnlySection.Add(table1);
        }
        else if (summary.ReturnOnlyCount > 0)
        {
            returnOnlySection.Add(new Paragraph(
                    $"Só volta na viagem: {summary.ReturnOnlyCount}. Exibindo: 0 (ocultos pelos filtros).")
                .SetFontSize(10));
        }
        else
        {
            returnOnlySection.Add(new Paragraph("Ninguém confirmou só volta para esta data.")
                .SetFontSize(10));
        }

        document.Add(returnOnlySection);

        // Grupo 2 — Demais confirmados
        document.Add(new Paragraph("Demais confirmados")
            .SetFontSize(14)
            .SetBold()
            .SetMarginBottom(6));

        if (callData.OtherItems.Count > 0)
        {
            var table2 = new Table(new float[] { 2.4f, 1.6f, 1.3f, 1.5f, 1.3f, 1.1f, 1.1f })
                .SetWidth(UnitValue.CreatePercentValue(100));

            table2.AddHeaderCell(new Cell().Add(new Paragraph("Nome")).AddStyle(headerStyle));
            table2.AddHeaderCell(new Cell().Add(new Paragraph("Instituição")).AddStyle(headerStyle));
            table2.AddHeaderCell(new Cell().Add(new Paragraph("Cidade")).AddStyle(headerStyle));
            table2.AddHeaderCell(new Cell().Add(new Paragraph("Telefone")).AddStyle(headerStyle));
            table2.AddHeaderCell(new Cell().Add(new Paragraph("Modalidade")).AddStyle(headerStyle));
            table2.AddHeaderCell(new Cell().Add(new Paragraph("Ida")).AddStyle(headerStyle));
            table2.AddHeaderCell(new Cell().Add(new Paragraph("Volta")).AddStyle(headerStyle));

            foreach (var item in callData.OtherItems)
            {
                var returnStatus = item.Mode == "outbound_only"
                    ? "Não se aplica"
                    : item.ReturnChecked ? "Conferido" : "Pendente";

                table2.AddCell(new Cell().Add(new Paragraph(item.FullName ?? "")).AddStyle(cellStyle));
                table2.AddCell(new Cell().Add(new Paragraph(item.Instituicao ?? "")).AddStyle(cellStyle));
                table2.AddCell(new Cell().Add(new Paragraph(item.Cidade ?? "")).AddStyle(cellStyle));
                table2.AddCell(new Cell().Add(new Paragraph(item.Telefone ?? "")).AddStyle(cellStyle));
                table2.AddCell(new Cell().Add(new Paragraph(item.ModeLabel ?? "")).AddStyle(cellStyle));
                table2.AddCell(new Cell().Add(new Paragraph(item.OutboundChecked ? "Conferido" : "Pendente")).AddStyle(cellStyle));
                table2.AddCell(new Cell().Add(new Paragraph(returnStatus)).AddStyle(cellStyle));
            }

            document.Add(table2);
        }
        else
        {
            document.Add(new Paragraph("Todos os confirmados exibidos estão em Só volta.")
                .SetFontSize(10));
        }

        document.Add(new Paragraph($"Campus Connect, {nowLocal.Year}")
            .SetFontSize(10)
            .SetTextAlignment(TextAlignment.CENTER)
            .SetMarginTop(20));

        var totalPages = pdfDocument.GetNumberOfPages();
        for (int i = 1; i <= totalPages; i++)
        {
            document.ShowTextAligned(
                new Paragraph($"Página {i} de {totalPages}").SetFontSize(9),
                30, 20, i, TextAlignment.LEFT, VerticalAlignment.BOTTOM, 0);
        }

        document.Close();

        return File(stream.ToArray(), "application/pdf", $"Chamada_{callData.Date}.pdf");
    }

    [HttpPost]
    [Authorize(Roles = "admin")]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("pdf-export")]
    public async Task<IActionResult> GenerateReportFull(
        string? instituicao,
        string? cidade,
        string? rota,
        SelectedFields? selectedFields,
        CancellationToken ct = default)
    {
        selectedFields ??= new SelectedFields();

        int selectedCount = 0;
        var columnWidths = new List<float>();

        if (selectedFields.Nome) { selectedCount++; columnWidths.Add(1f); }
        if (selectedFields.Instituicao) { selectedCount++; columnWidths.Add(1f); }
        if (selectedFields.Cidade) { selectedCount++; columnWidths.Add(1f); }
        if (selectedFields.Curso) { selectedCount++; columnWidths.Add(1f); }
        if (selectedFields.Rota) { selectedCount++; columnWidths.Add(1f); }
        if (selectedFields.Telefone) { selectedCount++; columnWidths.Add(1f); }
        if (selectedFields.Email) { selectedCount++; columnWidths.Add(1f); }
        if (selectedFields.Matricula) { selectedCount++; columnWidths.Add(1f); }
        if (selectedFields.Periodo) { selectedCount++; columnWidths.Add(1f); }

        if (columnWidths.Count == 0)
        {
            return BadRequest(new ApiErrorResponse
            {
                Code = "no_columns",
                Message = "Selecione pelo menos uma coluna para gerar o relatório."
            });
        }

        using var stream = new MemoryStream();
        using var pdfWriter = new PdfWriter(stream);
        using var pdfDocument = new PdfDocument(pdfWriter);
        var document = new Document(pdfDocument);

        var titulo = new Paragraph("Relatório Completo")
            .SetFontSize(24)
            .SetBold()
            .SetTextAlignment(TextAlignment.CENTER)
            .SetMarginBottom(10)
            .SetBorderBottom(new SolidBorder(ColorConstants.BLACK, 1));

        document.Add(titulo);

        string filtro = $"Filtro utilizado: {(!string.IsNullOrEmpty(instituicao) ? "Instituição: " + instituicao : "Todas as instituições")}" +
                        $" | {(!string.IsNullOrEmpty(cidade) ? "Cidade: " + cidade : "Todas as cidades")}" +
                        $" | {(!string.IsNullOrEmpty(rota) ? "Rota: " + rota : "Todas as rotas")}";

        document.Add(new Paragraph(filtro).SetFontSize(12).SetItalic().SetBold().SetTextAlignment(TextAlignment.CENTER).SetMarginBottom(5));
        document.Add(new Paragraph($"Data: {DateTime.Now:dd/MM/yyyy}").SetFontSize(12).SetBold().SetTextAlignment(TextAlignment.CENTER).SetMarginBottom(20));

        IQueryable<ApplicationUser> query = _dbContext.Users.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(rota))
        {
            query = query.Where(u => u.Rota.Contains(rota));
        }

        if (!string.IsNullOrWhiteSpace(cidade))
        {
            query = query.Where(u => u.Cidade.Contains(cidade));
        }

        if (!string.IsNullOrWhiteSpace(instituicao))
        {
            query = query.Where(u => u.Instituicao.Contains(instituicao));
        }

        var alunosFiltrados = await query
            .OrderBy(u => u.Nome)
            .ThenBy(u => u.Sobrenome)
            .ToListAsync(ct);

        float fontSize = 10f;
        if (selectedCount > 5) fontSize = 9f;
        if (selectedCount > 7) fontSize = 8f;

        var table = new Table(columnWidths.ToArray());
        table.SetWidth(UnitValue.CreatePercentValue(100));
        table.SetTextAlignment(TextAlignment.CENTER);
        table.SetBorder(Border.NO_BORDER);

        if (selectedFields.Nome) table.AddHeaderCell(new Cell().Add(new Paragraph("Nome").SetFontSize(fontSize).SetBold().SetTextAlignment(TextAlignment.CENTER)));
        if (selectedFields.Instituicao) table.AddHeaderCell(new Cell().Add(new Paragraph("Instituição").SetFontSize(fontSize).SetBold().SetTextAlignment(TextAlignment.CENTER)));
        if (selectedFields.Cidade) table.AddHeaderCell(new Cell().Add(new Paragraph("Cidade").SetFontSize(fontSize).SetBold().SetTextAlignment(TextAlignment.CENTER)));
        if (selectedFields.Curso) table.AddHeaderCell(new Cell().Add(new Paragraph("Curso").SetFontSize(fontSize).SetBold().SetTextAlignment(TextAlignment.CENTER)));
        if (selectedFields.Rota) table.AddHeaderCell(new Cell().Add(new Paragraph("Rota").SetFontSize(fontSize).SetBold().SetTextAlignment(TextAlignment.CENTER)));
        if (selectedFields.Telefone) table.AddHeaderCell(new Cell().Add(new Paragraph("Telefone").SetFontSize(fontSize).SetBold().SetTextAlignment(TextAlignment.CENTER)));
        if (selectedFields.Email) table.AddHeaderCell(new Cell().Add(new Paragraph("Email").SetFontSize(fontSize).SetBold().SetTextAlignment(TextAlignment.CENTER)));
        if (selectedFields.Matricula) table.AddHeaderCell(new Cell().Add(new Paragraph("Matrícula").SetFontSize(fontSize).SetBold().SetTextAlignment(TextAlignment.CENTER)));
        if (selectedFields.Periodo) table.AddHeaderCell(new Cell().Add(new Paragraph("Período").SetFontSize(fontSize).SetBold().SetTextAlignment(TextAlignment.CENTER)));

        foreach (var user in alunosFiltrados)
        {
            if (selectedFields.Nome)
                table.AddCell(new Cell().Add(new Paragraph($"{user.Nome ?? ""} {user.Sobrenome ?? ""}".Trim()).SetFontSize(fontSize)));
            if (selectedFields.Instituicao)
                table.AddCell(new Cell().Add(new Paragraph(user.Instituicao ?? "").SetFontSize(fontSize)));
            if (selectedFields.Cidade)
                table.AddCell(new Cell().Add(new Paragraph(user.Cidade ?? "").SetFontSize(fontSize)));
            if (selectedFields.Curso)
                table.AddCell(new Cell().Add(new Paragraph(user.Curso ?? "").SetFontSize(fontSize)));
            if (selectedFields.Rota)
                table.AddCell(new Cell().Add(new Paragraph(user.Rota ?? "").SetFontSize(fontSize)));
            if (selectedFields.Telefone)
                table.AddCell(new Cell().Add(new Paragraph(user.PhoneNumber ?? "").SetFontSize(fontSize)));
            if (selectedFields.Email)
                table.AddCell(new Cell().Add(new Paragraph(user.Email ?? "").SetFontSize(fontSize)));
            if (selectedFields.Matricula)
                table.AddCell(new Cell().Add(new Paragraph(user.Matricula ?? "").SetFontSize(fontSize)));
            if (selectedFields.Periodo)
                table.AddCell(new Cell().Add(new Paragraph(user.Periodo ?? "").SetFontSize(fontSize)));
        }

        document.Add(table);

        document.Add(new Paragraph($"Campus Connect, {DateTime.Now:yyyy}")
            .SetFontSize(10)
            .SetTextAlignment(TextAlignment.CENTER)
            .SetMarginTop(20));

        document.Close();

        return File(stream.ToArray(), "application/pdf", $"Relatorio_Geral{DateTime.Now:ddMMyyyy}.pdf");
    }
}

public class SelectedFields
{
    public bool Nome { get; set; }
    public bool Sobrenome { get; set; }
    public bool Instituicao { get; set; }
    public bool Curso { get; set; }
    public bool Telefone { get; set; }
    public bool Email { get; set; }
    public bool Matricula { get; set; }
    public bool Periodo { get; set; }
    public bool Cidade { get; set; }
    public bool Rota { get; set; }
}
