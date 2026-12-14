using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using AssettoServer.Server.Configuration;
using AssettoServer.Server.Runtime;
using AssettoServer.Utils;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace AssettoServer.Network.Http;

[ApiController]
public class ContentManagerController : ControllerBase
{
    private readonly ACServerConfiguration _configuration;
    private readonly ContentDownloadMonitor? _downloads;

    public ContentManagerController(ACServerConfiguration configuration, ContentDownloadMonitor? downloads = null)
    {
        _configuration = configuration;
        _downloads = downloads;
    }

    [HttpGet("/content/car/{carId}")]
    [HttpHead("/content/car/{carId}")]
    public IActionResult GetCarZip(string carId, string? password = null)
    {
        if (!ValidatePassword(password)) return Unauthorized();
        if (_configuration.ContentConfiguration?.Cars == null 
            || !_configuration.ContentConfiguration.Cars.TryGetValue(carId, out var car)
            || car.File == null) return NotFound();

        return CreateFileDownload(car.File);
    }

    [HttpGet("/content/skin/{carId}/{skinId}")]
    [HttpHead("/content/skin/{carId}/{skinId}")]
    public IActionResult GetSkinZip(string carId, string skinId, string? password = null)
    {
        if (!ValidatePassword(password)) return Unauthorized();
        if (_configuration.ContentConfiguration?.Cars == null 
            || !_configuration.ContentConfiguration.Cars.TryGetValue(carId, out var car)
            || car.Skins == null
            || !car.Skins.TryGetValue(skinId, out var skin)
            || skin.File == null) return NotFound();

        return CreateFileDownload(skin.File);
    }

    [HttpGet("/content/track")]
    [HttpHead("/content/track")]
    public IActionResult GetTrackZip(string? password = null)
    {
        if (!ValidatePassword(password)) return Unauthorized();
        if (_configuration.ContentConfiguration?.Track?.File == null) return NotFound();

        return CreateFileDownload(_configuration.ContentConfiguration.Track.File);
    }

    private IActionResult CreateFileDownload(string path)
    {
        var fileName = Path.GetFileName(path);
        Stream source = System.IO.File.OpenRead(path);
        if (_configuration.WrapperParams is { DownloadSpeedLimit: > 0 } limits)
            source = new BandwidthLimitedStream(source, limits.DownloadSpeedLimit);

        return _downloads != null && HttpMethods.IsGet(Request.Method)
            ? new TrackedZip(source, fileName, _downloads)
            : File(source, "application/zip", fileName);
    }

    private sealed class TrackedZip(Stream source, string fileName, ContentDownloadMonitor downloads) : IActionResult
    {
        public async Task ExecuteResultAsync(ActionContext context)
        {
            await using var input = source;
            var http = context.HttpContext;
            http.Response.ContentLength = input.Length;
            await Results.Stream(output => downloads.SendAsync(http.Connection.RemoteIpAddress,
                fileName, input, output, http.RequestAborted), "application/zip", fileName).ExecuteAsync(http);
        }
    }

    private bool ValidatePassword(string? input)
    {
        if (string.IsNullOrEmpty(_configuration.Server.Password)
            || _configuration.WrapperParams is { DownloadPasswordOnly: false }) return true;

        return input is { Length: 40 } && input.All(Uri.IsHexDigit)
            && CryptographicOperations.FixedTimeEquals(Convert.FromHexString(input),
                SHA1.HashData(Encoding.UTF8.GetBytes($"tanidolizedhoatzin{_configuration.Server.Password}")));
    }
}
