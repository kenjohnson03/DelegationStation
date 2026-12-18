using DelegationStation.Interfaces;
using DelegationStationShared;
using DelegationStationShared.Enums;
using DelegationStationShared.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Text;

namespace DelegationStation.API
{
    [ApiController]
    [Route("api")]
    [Authorize]
    public class BulkDeviceController : Controller
    {
        private readonly ILogger _logger;
        private IDeviceDBService _deviceDBService;
        private IDeviceTagDBService _deviceTagDBService;
        private readonly IAuthorizationService _authorizationService;
        private readonly IUserMembershipService _membership;
        public BulkDeviceController(IDeviceDBService deviceService, IDeviceTagDBService deviceTagDBService, ILogger<BulkDeviceController> logger, IAuthorizationService authorizationService, IUserMembershipService membership)
        {
            _logger = logger;
            _deviceDBService = deviceService;
            _deviceTagDBService = deviceTagDBService;
            _authorizationService = authorizationService;
            _membership = membership;
        }

        [HttpGet("BulkDevice")]
        public async Task<IActionResult> Download(string id = "")
        {

            // There's other validation done later on in the code prior to the database call, which I didn't remove since it's called by other code
            // But wanted to ensure we do validation as close to the call as possible
            string sanitizedID = validateInput(id);
            if (sanitizedID == "")
            {
                return BadRequest("Invalid tag id provided");
            }

            if (await _membership.GetMembershipAsync(User) == null)
                return StatusCode(StatusCodes.Status503ServiceUnavailable, Services.UserMembershipService.LookupFailedMessage);

            DeviceTag? tag = null;
            try
            {
                tag = await _deviceTagDBService.GetDeviceTagAsync(sanitizedID);
            }
            catch (Exception ex)
            {
                _logger.LogError($"BulkDeviceController Download error getting tag {sanitizedID}.\nError: {ex.Message}");
                return BadRequest("Unable to find tag");
            }

            if (tag == null)
            {
                return BadRequest("Unable to find tag");
            }

            if ((await _authorizationService.AuthorizeAsync(User, tag, Authorization.DeviceTagOperations.Read)).Succeeded == false)
            {
                if (_membership.Notification == Services.UserMembershipService.LookupFailedMessage)
                    return StatusCode(StatusCodes.Status503ServiceUnavailable, _membership.Notification);
                return StatusCode(StatusCodes.Status403Forbidden, _membership.Notification ?? "Not authorized to download devices for this tag.");
            }

            string fileName = "Devices.csv";
            List<Device> devices = await _deviceDBService.GetDevicesByTagAsync(sanitizedID);
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("Make,Model,SerialNumber,OS,PreferredHostname,Action,State,AddedBy");
            
            if (!string.IsNullOrEmpty(sanitizedID))
            {
                string deviceOSstring = "";

                foreach (Device device in devices)
                {
                    if (device.Make.Contains(","))
                    {
                        device.Make = "\"" + device.Make + "\"";
                    }
                    if (device.Model.Contains(","))
                    {
                        device.Model = "\"" + device.Model + "\"";
                    }
                    if (device.SerialNumber.Contains(","))
                    {
                        device.SerialNumber = "\"" + device.SerialNumber + "\"";
                    }
                    if( device.OS == null )
                    {
                        deviceOSstring = "-- unknown --";
                    }
                    else
                    {
                        deviceOSstring = Enum.GetName(typeof(DeviceOS), device.OS) ?? "";
                    }

                    string deviceStatusString = device.Status == DeviceStatus.NonSyncing
                        ? "Non-Syncing"
                        : device.Status.ToString();
                    sb.AppendLine($"{device.Make},{device.Model},{device.SerialNumber},{deviceOSstring},{device.PreferredHostname},,{deviceStatusString},{device.AddedBy}");
                }
            }

            byte[] fileBytes = Encoding.ASCII.GetBytes(sb.ToString());

            return File(fileBytes, "text/csv", fileName);
        }

        public string validateInput(string id)
        {
            if (string.IsNullOrEmpty(id))
            {
                _logger.LogError("BulkDeviceController Download error: Tag Id Empty");
                return "";
            }

            if (!System.Text.RegularExpressions.Regex.Match(id, DSConstants.GUID_REGEX).Success)
            {
                // Protecting against log injection
                string loggableID = id.Replace("\n", "").Replace("\r", "").Replace("\t", "");
                _logger.LogError($"BulkDeviceController Download error: Tag Id provided is not a valid GUID: {loggableID}");
                return "";
            }

            return id.Replace("\n", "").Replace("\r", "").Replace("\t", "");
        }


    }
}
