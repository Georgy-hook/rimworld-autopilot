namespace RIMAPI.Models
{
    // A changed optional food target is a completed review, not a server error
    // and not evidence of an assigned or completed meal.
    public class PawnIngestResultDto : RIMAPI.Core.ApiResult
    {
        public bool Applied { get; set; }
        public bool InProgress { get; set; }
        public bool Blocked { get; set; }
        public bool ReviewComplete { get; set; } = true;
        public string Reason { get; set; }
        public int PawnId { get; set; }
        public int? TargetThingId { get; set; }
    }
}
