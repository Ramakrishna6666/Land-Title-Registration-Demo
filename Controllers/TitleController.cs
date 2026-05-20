using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Newtonsoft.Json;

namespace LandTitleRegistration.Controllers
{
    /// <summary>
    /// Handles land title registration, search, and document retrieval.
    /// Cloud-ready implementation using AWS services for configuration, session state, and caching.
    /// </summary>
    public class TitleController
    {
        private readonly TitleService _service;
        private readonly ConfigurationService _configService;
        private readonly RedisSessionService _sessionService;
        private readonly IConfiguration _configuration;
        private readonly HttpClient _httpClient;

        public TitleController(
            TitleService service, 
            ConfigurationService configService,
            RedisSessionService sessionService,
            IConfiguration configuration,
            HttpClient httpClient)
        {
            _service = service;
            _configService = configService;
            _sessionService = sessionService;
            _configuration = configuration;
            _httpClient = httpClient;
        }

        // FIXED cr-dotnet-0011: Service URLs now retrieved from AWS Systems Manager Parameter Store
        // instead of being hard-coded. This enables environment-specific configuration without code changes.
        private async Task<string> GetServiceUrlAsync(string serviceName)
        {
            var parameterName = $"/landtitle/ServiceUrls/{serviceName}";
            var url = await _configService.GetParameterAsync(parameterName);
            
            // Fallback to configuration for local development
            if (string.IsNullOrEmpty(url))
            {
                url = _configuration[$"ServiceUrls:{serviceName}"];
            }
            
            return url;
        }

        // FIXED cr-dotnet-0001: File paths now use environment variables and Path.Combine
        // for cross-platform compatibility. Paths are configured through appsettings.json
        // and can be mounted as EFS volumes in ECS/EKS.
        private async Task<string> GetFilePathAsync(string pathName)
        {
            // Check environment variable first
            var envPath = Environment.GetEnvironmentVariable($"LANDTITLE_{pathName.ToUpper()}");
            if (!string.IsNullOrEmpty(envPath))
                return envPath;

            // Try AWS Parameter Store
            var parameterName = $"/landtitle/FilePaths/{pathName}";
            var path = await _configService.GetParameterAsync(parameterName);
            
            // Fallback to configuration
            if (string.IsNullOrEmpty(path))
            {
                path = _configuration[$"FilePaths:{pathName}"];
            }
            
            return path;
        }

        // FIXED cr-dotnet-0017: Port now retrieved from environment variable or AWS Cloud Map
        // instead of being hard-coded. This enables dynamic port assignment by cloud orchestrators.
        private int GetServicePort()
        {
            var portStr = Environment.GetEnvironmentVariable("PORT") 
                       ?? Environment.GetEnvironmentVariable("ASPNETCORE_PORT")
                       ?? "8080";
            return int.Parse(portStr);
        }

        public async Task<Dictionary<string, object>> RegisterTitle(
            string ownerName, string parcelId,
            string propertyAddress, string titleType, string sessionId)
        {
            // FIXED cr-dotnet-0045 & cr-dotnet-0126: Replaced in-process HttpSessionState 
            // with Amazon ElastiCache for Redis. This enables stateless horizontal scaling
            // across multiple ECS tasks or Kubernetes pods.
            await _sessionService.SetAsync(sessionId, "CurrentOwner", ownerName);
            await _sessionService.SetAsync(sessionId, "ActiveParcel", parcelId);
            await _sessionService.SetAsync(sessionId, "RegistrationStep", "initiated");

            var result = await _service.CreateRegistration(ownerName, parcelId, propertyAddress, titleType);

            // FIXED cr-dotnet-0006: Replaced static in-memory collection with Redis distributed cache
            // to provide shared state across all application instances
            await _sessionService.SetCacheAsync(parcelId, result, TimeSpan.FromHours(24));

            return result;
        }

        public async Task<Dictionary<string, object>> GetTitleStatus(string parcelId, string sessionId)
        {
            // FIXED cr-dotnet-0045: Reading session state from Redis instead of in-process session
            var sessionOwner = await _sessionService.GetAsync<string>(sessionId, "CurrentOwner");

            var archivePath = await GetFilePathAsync("ArchivePath");
            var fullPath = Path.Combine(archivePath, parcelId + ".pdf");

            return new Dictionary<string, object>
            {
                ["parcelId"]     = parcelId,
                ["sessionOwner"] = sessionOwner,
                ["details"]      = await _service.GetTitleByParcel(parcelId),
                ["archivePath"]  = fullPath
            };
        }

        // FIXED cr-dotnet-0037: Converted synchronous HttpClient calls to async/await pattern
        // for improved throughput in high-concurrency cloud environments
        public async Task<string> FetchDocumentFromService(string docId)
        {
            // FIXED cr-dotnet-0011: Service URL retrieved from Parameter Store
            var documentServiceUrl = await GetServiceUrlAsync("DocumentServiceUrl");
            
            var url = $"{documentServiceUrl}?id={docId}";
            var response = await _httpClient.GetAsync(url);
            response.EnsureSuccessStatusCode();
            
            return await response.Content.ReadAsStringAsync();
        }

        // FIXED cr-dotnet-0040: Replaced Windows Registry access with AWS Systems Manager Parameter Store
        // Registry doesn't exist on Linux containers, Azure App Service on Linux, AWS Lambda, or any non-Windows runtime
        public async Task<string> GetSystemArchivePath()
        {
            // Configuration values are stored hierarchically in Parameter Store
            // and accessible from any container or instance without Windows dependencies
            var archivePath = await GetFilePathAsync("ArchivePath");
            return archivePath;
        }

        public async Task<Dictionary<string, object>> ExportTitleReport(string month, string year)
        {
            var tempExportPath = await GetFilePathAsync("TempExport");
            var logPath = await GetFilePathAsync("LogPath");
            var port = GetServicePort();
            
            // Use Path.Combine for cross-platform path construction
            string filePath = Path.Combine(tempExportPath, $"report_{month}_{year}.xlsx");
            
            return new Dictionary<string, object>
            {
                ["exportPath"] = filePath,
                ["port"]       = port,
                ["logPath"]    = logPath,
                ["result"]     = await _service.GenerateMonthlyReport(month, year)
            };
        }
    }

    // FIXED cr-dotnet-0006: Removed static in-memory cache class
    // Caching is now handled by RedisSessionService using Amazon ElastiCache for Redis
    // This provides distributed caching with TTL, shared across all instances
}
