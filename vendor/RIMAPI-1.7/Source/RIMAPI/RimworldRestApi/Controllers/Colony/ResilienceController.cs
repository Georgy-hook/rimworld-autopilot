using System.Net;
using System.Threading.Tasks;
using RIMAPI.Core;
using RIMAPI.Http;
using RIMAPI.Helpers;
using RIMAPI.Models;
namespace RIMAPI.Controllers
{
    public class ResilienceController : BaseController
    {
        [Get("/api/v1/resilience/context")]
        public async Task Context(RimApiContext context)
        { await context.SendJsonResponse(ResilienceAutomationHelper.Context(RequestParser.GetMapId(context))); }
        [Get("/api/v1/resilience/area-status")]
        public async Task AreaStatus(RimApiContext context)
        {
            var mapId = RequestParser.GetMapId(context);
            var pawnId = RequestParser.GetIntParameter(context, "pawn_id");
            var areaId = RequestParser.HasParameter(context, "area_id") ? RequestParser.GetIntParameter(context, "area_id") : -1;
            var doctorId = RequestParser.HasParameter(context, "doctor_id") ? RequestParser.GetIntParameter(context, "doctor_id") : -1;
            await context.SendJsonResponse(EnvironmentalAreaHelper.AreaStatus(mapId, pawnId, areaId, doctorId));
        }
        [Post("/api/v1/resilience/order")]
        public async Task Order(RimApiContext context)
        { await context.SendJsonResponse(ResilienceAutomationHelper.Execute(await context.Request.ReadBodyAsync<ResilienceOrderRequestDto>())); }
    }
}
