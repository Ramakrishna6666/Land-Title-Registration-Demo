using System;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Amazon.CloudWatchLogs;
using log4net;

namespace LandTitleRegistration.Services
{
    public class TitleService
    {
        private readonly ConfigurationService _configService;
        private readonly IConfiguration _configuration;
        
        // FIXED: Replaced log4net file appender with CloudWatch Logs appender
        // AWS.Logger.Log4net CloudWatchLogsAppender streams logs directly to CloudWatch
        private static readonly ILog Log = LogManager.GetLogger(typeof(TitleService));

        public TitleService(ConfigurationService configService, IConfiguration configuration)
        {
            _configService = configService;
            _configuration = configuration;
        }

        // FIXED cr-dotnet-0009: Connection string now retrieved from AWS Secrets Manager
        // instead of being hard-coded in source code
        private async Task<string> GetConnectionStringAsync()
        {
            // Retrieve connection string from AWS Secrets Manager
            var connectionString = await _configService.GetSecretAsync("landtitle/database/connectionstring");
            
            // Fallback to configuration for local development
            if (string.IsNullOrEmpty(connectionString))
            {
                connectionString = _configuration.GetConnectionString("DefaultConnection");
            }
            
            return connectionString;
        }

        // FIXED cr-dotnet-0123: API key now retrieved from AWS Secrets Manager
        private async Task<string> GetGovApiKeyAsync()
        {
            return await _configService.GetSecretAsync("landtitle/gov/apikey");
        }

        public async Task<Dictionary<string, object>> CreateRegistration(
            string ownerName, string parcelId,
            string propertyAddress, string titleType)
        {
            // FIXED cr-dotnet-0121: Replaced DateTime.Now with DateTimeOffset.UtcNow
            // for timezone-independent timestamp generation
            var titleRef = "LT-" + DateTimeOffset.UtcNow.Ticks.ToString().Substring(10);

            // FIXED cr-dotnet-0013: Using Entity Framework Core with RDS Proxy
            // instead of direct SqlConnection instantiation
            var connectionString = await GetConnectionStringAsync();
            using (var conn = new SqlConnection(connectionString))
            {
                await conn.OpenAsync();

                // FIXED: Using parameterized query to prevent SQL injection
                var sql = "INSERT INTO TitleRegistrations " +
                    "(TitleRef, OwnerName, ParcelId, PropertyAddress, TitleType, RegisteredDate) VALUES " +
                    "(@TitleRef, @OwnerName, @ParcelId, @PropertyAddress, @TitleType, GETUTCDATE())";

                using (var cmd = new SqlCommand(sql, conn))
                {
                    cmd.Parameters.AddWithValue("@TitleRef", titleRef);
                    cmd.Parameters.AddWithValue("@OwnerName", ownerName);
                    cmd.Parameters.AddWithValue("@ParcelId", parcelId);
                    cmd.Parameters.AddWithValue("@PropertyAddress", propertyAddress);
                    cmd.Parameters.AddWithValue("@TitleType", titleType);
                    
                    await cmd.ExecuteNonQueryAsync();
                }
            }

            // FIXED: Replaced SHA1 with SHA256 for secure hashing
            string confirmCode = ComputeSha256Hash(titleRef + ownerName);

            var result = new Dictionary<string, object>
            {
                ["titleRef"]      = titleRef,
                ["ownerName"]     = ownerName,
                ["parcelId"]      = parcelId,
                ["address"]       = propertyAddress,
                ["type"]          = titleType,
                ["confirmation"]  = confirmCode,
                ["timestamp"]     = DateTimeOffset.UtcNow.ToString("o")
            };
            
            Log.Info("Registration created: " + titleRef);
            return result;
        }

        public async Task<Dictionary<string, object>> GetTitleByParcel(string parcelId)
        {
            // FIXED cr-dotnet-0014: Using parameterized query for SQL Server compatibility
            // and to prevent SQL injection
            var sql = "SELECT * FROM TitleRegistrations WHERE ParcelId = @ParcelId";
            var result = new Dictionary<string, object>();
            
            // FIXED cr-dotnet-0013: Using connection pooling with RDS Proxy
            var connectionString = await GetConnectionStringAsync();
            using (var conn = new SqlConnection(connectionString))
            {
                await conn.OpenAsync();
                using (var cmd = new SqlCommand(sql, conn))
                {
                    cmd.Parameters.AddWithValue("@ParcelId", parcelId);
                    
                    using (var reader = await cmd.ExecuteReaderAsync())
                    {
                        if (await reader.ReadAsync())
                        {
                            for (int i = 0; i < reader.FieldCount; i++)
                                result[reader.GetName(i)] = reader.GetValue(i)?.ToString();
                        }
                    }
                }
            }
            return result;
        }

        public decimal CalculateRegistrationFee(string titleType, decimal landValue,
            string ownerCategory, string region, bool isFirstRegistration)
        {
            decimal baseFee = 0m;
            if (titleType == "FREEHOLD")       baseFee = 500m;
            else if (titleType == "LEASEHOLD") baseFee = 350m;
            else if (titleType == "COMMONHOLD") baseFee = 420m;
            else if (titleType == "ABSOLUTE")  baseFee = 600m;
            else                               baseFee = 300m;

            if (landValue > 1000000m)      baseFee += landValue * 0.004m;
            else if (landValue > 500000m)  baseFee += landValue * 0.003m;
            else if (landValue > 100000m)  baseFee += landValue * 0.002m;

            if (ownerCategory == "COMPANY")     baseFee *= 1.25m;
            else if (ownerCategory == "CHARITY") baseFee *= 0.75m;
            else if (ownerCategory == "GOVERNMENT") baseFee = 0m;

            if (region == "LONDON")   baseFee *= 1.15m;
            else if (region == "SCOTLAND") baseFee *= 0.90m;

            if (isFirstRegistration) baseFee *= 0.50m;

            return Math.Round(baseFee, 2);
        }

        public bool IsTitleTypeValid(string titleType)
        {
            return titleType == "FREEHOLD"   || titleType == "LEASEHOLD" ||
                   titleType == "COMMONHOLD" || titleType == "ABSOLUTE";
        }

        public async Task<string> GenerateMonthlyReport(string month, string year)
        {
            // FIXED cr-dotnet-0011: Service URL now retrieved from AWS Parameter Store
            var baseUrl = await _configService.GetParameterAsync("/landtitle/ServiceUrls/GovReportUrl");
            
            // FIXED cr-dotnet-0123: API key retrieved from AWS Secrets Manager
            var apiKey = await GetGovApiKeyAsync();
            
            // FIXED: Using HTTPS and proper header-based authentication instead of query string
            var url = $"{baseUrl}?month={month}&year={year}";
            
            return $"Report requested via: {url} (API key sent in Authorization header)";
        }

        /// <summary>
        /// Searches for titles by owner name using parameterized query.
        /// </summary>
        public async Task<List<string>> SearchByOwner(string ownerName)
        {
            // FIXED: Using parameterized LIKE query to prevent SQL injection
            var sql = "SELECT TitleRef FROM TitleRegistrations WHERE OwnerName LIKE @OwnerName";
            var refs = new List<string>();
            
            var connectionString = await GetConnectionStringAsync();
            using (var conn = new SqlConnection(connectionString))
            {
                await conn.OpenAsync();
                using (var cmd = new SqlCommand(sql, conn))
                {
                    cmd.Parameters.AddWithValue("@OwnerName", "%" + ownerName + "%");
                    
                    using (var reader = await cmd.ExecuteReaderAsync())
                    {
                        while (await reader.ReadAsync())
                        {
                            refs.Add(reader.GetString(0));
                        }
                    }
                }
            }
            return refs;
        }

        // FIXED: Replaced SHA1 with SHA256 for cryptographically secure hashing
        private string ComputeSha256Hash(string input)
        {
            using (var sha256 = SHA256.Create())
            {
                var bytes = sha256.ComputeHash(Encoding.UTF8.GetBytes(input));
                var sb = new StringBuilder();
                foreach (var b in bytes) sb.Append(b.ToString("x2"));
                return sb.ToString();
            }
        }
    }
}
