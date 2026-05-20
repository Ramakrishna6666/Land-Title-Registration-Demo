using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Amazon;
using Amazon.SimpleSystemsManagement;
using Amazon.SimpleSystemsManagement.Model;
using Amazon.SecretsManager;
using Amazon.SecretsManager.Model;
using Microsoft.Extensions.Configuration;

namespace LandTitleRegistration.Services
{
    /// <summary>
    /// Provides cloud-native configuration management using AWS Systems Manager Parameter Store
    /// and AWS Secrets Manager for secure credential storage.
    /// </summary>
    public class ConfigurationService
    {
        private readonly IConfiguration _configuration;
        private readonly IAmazonSimpleSystemsManagement _ssmClient;
        private readonly IAmazonSecretsManager _secretsClient;
        private readonly Dictionary<string, string> _parameterCache;
        private readonly Dictionary<string, string> _secretCache;

        public ConfigurationService(IConfiguration configuration)
        {
            _configuration = configuration;
            var region = RegionEndpoint.GetBySystemName(
                Environment.GetEnvironmentVariable("AWS_REGION") ?? "us-east-1");
            
            _ssmClient = new AmazonSimpleSystemsManagementClient(region);
            _secretsClient = new AmazonSecretsManagerClient(region);
            _parameterCache = new Dictionary<string, string>();
            _secretCache = new Dictionary<string, string>();
        }

        /// <summary>
        /// Retrieves a parameter from AWS Systems Manager Parameter Store.
        /// Falls back to local configuration if AWS is unavailable (for local development).
        /// </summary>
        public async Task<string> GetParameterAsync(string parameterName)
        {
            if (_parameterCache.ContainsKey(parameterName))
                return _parameterCache[parameterName];

            try
            {
                var request = new GetParameterRequest
                {
                    Name = parameterName,
                    WithDecryption = true
                };

                var response = await _ssmClient.GetParameterAsync(request);
                var value = response.Parameter.Value;
                _parameterCache[parameterName] = value;
                return value;
            }
            catch (Exception)
            {
                // Fallback to local configuration for development
                return _configuration[parameterName];
            }
        }

        /// <summary>
        /// Retrieves a secret from AWS Secrets Manager.
        /// Falls back to local configuration if AWS is unavailable (for local development).
        /// </summary>
        public async Task<string> GetSecretAsync(string secretName)
        {
            if (_secretCache.ContainsKey(secretName))
                return _secretCache[secretName];

            try
            {
                var request = new GetSecretValueRequest
                {
                    SecretId = secretName
                };

                var response = await _secretsClient.GetSecretValueAsync(request);
                var value = response.SecretString;
                _secretCache[secretName] = value;
                return value;
            }
            catch (Exception)
            {
                // Fallback to local configuration for development
                return _configuration[secretName];
            }
        }

        /// <summary>
        /// Gets a configuration value with environment variable override support.
        /// Priority: Environment Variable > AWS Parameter Store > appsettings.json
        /// </summary>
        public async Task<string> GetConfigValueAsync(string key)
        {
            // Check environment variable first
            var envValue = Environment.GetEnvironmentVariable(key);
            if (!string.IsNullOrEmpty(envValue))
                return envValue;

            // Try AWS Parameter Store
            var parameterName = $"/landtitle/{key}";
            return await GetParameterAsync(parameterName);
        }
    }
}
