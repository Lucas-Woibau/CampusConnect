namespace CampusConnect.Models;

public sealed class HomeTripPageViewModel
{
    public bool IsAuthenticated { get; set; }
    public string InitialStateJson { get; set; } = "{}";
    public bool CanOperateRoutes { get; set; }
    public string RouteTrackerInitialStateJson { get; set; } = "{}";
}

public sealed class CallPageViewModel
{
    public string SelectedDate { get; set; } = "";
    public string? Instituicao { get; set; }
    public string? Cidade { get; set; }
    public string? Rota { get; set; }
    public List<string> InstituicoesDisponiveis { get; set; } = new();
    public List<string> CidadesDisponiveis { get; set; } = new();
    public List<string> RotasDisponiveis { get; set; } = new();
    public string InitialStateJson { get; set; } = "{}";
}

public sealed class TripListStateDto
{
    public string ServerNowLocal { get; set; } = "";
    public string TimeZone { get; set; } = "";
    public string TodayDate { get; set; } = "";
    public string TomorrowDate { get; set; } = "";
    public string DefaultDate { get; set; } = "";
    public string SelectedDate { get; set; } = "";
    public string SelectedDateLabel { get; set; } = "";
    public string SelectedDateShort { get; set; } = "";
    public bool IsToday { get; set; }
    public bool IsTomorrow { get; set; }
    public string Phase { get; set; } = "";
    public string TodayPhase { get; set; } = "";
    public string DepartureTime { get; set; } = "";
    public string OutboundCutoffTime { get; set; } = "";
    public string ReturnDepartureTime { get; set; } = "";
    public string ReturnCutoffTime { get; set; } = "";
    public bool IsAdmin { get; set; }
    public bool CanSelectRoundTrip { get; set; }
    public bool CanSelectOutboundOnly { get; set; }
    public bool CanSelectReturnOnly { get; set; }
    public bool CanRemoveEntry { get; set; }
    public bool ReturnFull { get; set; }
    public bool NoTripToday { get; set; }
    public MyTripEntryDto? MyEntry { get; set; }
    public TripSummaryDto Summary { get; set; } = new();
    public List<InstitutionCountDto> Institutions { get; set; } = new();
}

public sealed class MyTripEntryDto
{
    public string Mode { get; set; } = "";
    public string ModeLabel { get; set; } = "";
    public bool AddedAfterOutboundCutoff { get; set; }
    public string ConfirmedDate { get; set; } = "";
    public string ConfirmedTime { get; set; } = "";
    public string? UpdatedDate { get; set; }
    public string? UpdatedTime { get; set; }
    public bool IsUpdated { get; set; }
}

public sealed class TripSummaryDto
{
    public int TotalDistinct { get; set; }
    public int OutboundCount { get; set; }
    public int ReturnCount { get; set; }
    public int RoundTripCount { get; set; }
    public int OutboundOnlyCount { get; set; }
    public int ReturnOnlyCount { get; set; }
    public int PeakCount { get; set; }
    public string VehicleCode { get; set; } = "";
    public string VehicleLabel { get; set; } = "";
    public string SuggestedVehicleCode { get; set; } = "";
    public string SuggestedVehicleLabel { get; set; } = "";
    public int VehicleCapacity { get; set; }
    public string VehicleSource { get; set; } = "";
    public int ReturnRemainingSeats { get; set; }
    public int ReturnOverCapacityBy { get; set; }
    public int VanMaxSeats { get; set; }
    public int MicrobusMaxSeats { get; set; }
    public int BusMaxSeats { get; set; }
    public int OutboundCheckedCount { get; set; }
    public int ReturnCheckedCount { get; set; }
    public int ReturnOnlyCheckedCount { get; set; }
}

public sealed class InstitutionCountDto
{
    public string Name { get; set; } = "";
    public int Count { get; set; }
}

public sealed class ConfirmTripRequest
{
    public string? Date { get; set; }
    public string? Mode { get; set; }
}

public sealed class ConfirmTripResponse
{
    public string Action { get; set; } = "";
    public string Message { get; set; } = "";
    public TripListStateDto State { get; set; } = new();
}

public sealed class RemoveTripRequest
{
    public string? Date { get; set; }
}

public sealed class RemoveTripResponse
{
    public bool Removed { get; set; }
    public string Message { get; set; } = "";
    public TripListStateDto State { get; set; } = new();
}

public sealed class CallDataDto
{
    public string Date { get; set; } = "";
    public string DateLabel { get; set; } = "";
    public string Phase { get; set; } = "";
    public string DepartureTime { get; set; } = "";
    public string OutboundCutoffTime { get; set; } = "";
    public string ReturnDepartureTime { get; set; } = "";
    public string ReturnCutoffTime { get; set; } = "";
    public CallFiltersDto Filters { get; set; } = new();
    public TripSummaryDto TripSummary { get; set; } = new();
    public FilteredCountsDto FilteredCounts { get; set; } = new();
    public List<CallEntryItemDto> ReturnOnlyItems { get; set; } = new();
    public List<CallEntryItemDto> OtherItems { get; set; } = new();
    public string WhatsappText { get; set; } = "";
}

public sealed class CallFiltersDto
{
    public string Instituicao { get; set; } = "";
    public string Cidade { get; set; } = "";
    public string Rota { get; set; } = "";
    public int ActiveCount { get; set; }
    public string Description { get; set; } = "nenhum";
}

public sealed class FilteredCountsDto
{
    public int TotalVisible { get; set; }
    public int ReturnOnlyVisible { get; set; }
    public int ReturnOnlyCheckedVisible { get; set; }
    public int OthersVisible { get; set; }
}

public sealed class CallEntryItemDto
{
    public int EntryId { get; set; }
    public string FullName { get; set; } = "";
    public string Instituicao { get; set; } = "";
    public string Cidade { get; set; } = "";
    public string Rota { get; set; } = "";
    public string? Telefone { get; set; }
    public string? TelefoneHref { get; set; }
    public string Mode { get; set; } = "";
    public string ModeLabel { get; set; } = "";
    public bool AddedAfterOutboundCutoff { get; set; }
    public bool OutboundChecked { get; set; }
    public bool ReturnChecked { get; set; }
}

public sealed class ToggleCheckRequest
{
    public int EntryId { get; set; }
    public string? Leg { get; set; }
    public bool Checked { get; set; }
    public string? Instituicao { get; set; }
    public string? Cidade { get; set; }
    public string? Rota { get; set; }
}

public sealed class ToggleCheckResponse
{
    public int EntryId { get; set; }
    public string Leg { get; set; } = "";
    public bool Checked { get; set; }
    public TripSummaryDto TripSummary { get; set; } = new();
    public FilteredCountsDto FilteredCounts { get; set; } = new();
}

public sealed class SetTripVehicleRequest
{
    public string? Date { get; set; }
    public string? VehicleCode { get; set; }
    public string? Instituicao { get; set; }
    public string? Cidade { get; set; }
    public string? Rota { get; set; }
}

public sealed class SetTripVehicleResponse
{
    public string Message { get; set; } = "";
    public CallDataDto CallData { get; set; } = new();
}

public sealed class ApiErrorResponse
{
    public string Code { get; set; } = "";
    public string Message { get; set; } = "";
    public TripListStateDto? State { get; set; }
}
