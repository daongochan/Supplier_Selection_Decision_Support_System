using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SupplierSelectionDSS.Services;
using SupplierSelectionDSS.Web.Extensions;

namespace SupplierSelectionDSS.Controllers;

[Authorize]
public class NotificationController : Controller
{
    private readonly WorkflowNotificationService _notificationService;

    public NotificationController(WorkflowNotificationService notificationService)
    {
        _notificationService = notificationService;
    }

    [HttpGet]
    [Route("Notifications/Pending")]
    public async Task<IActionResult> Pending()
    {
        var userId = User.GetUserId();
        var role = User.GetRole();
        var result = await _notificationService.GetPendingNotificationsAsync(userId, role);
        return Ok(result);
    }
}
