using System;
using System.Threading.Tasks;
using StackExchange.Redis;
using Newtonsoft.Json;

namespace LandTitleRegistration.Services
{
    /// <summary>
    /// Provides distributed session state management using Amazon ElastiCache for Redis.
    /// Replaces in-process HttpSessionState to enable stateless horizontal scaling.
    /// </summary>
    public class RedisSessionService
    {
        private readonly IConnectionMultiplexer _redis;
        private readonly IDatabase _database;
        private readonly TimeSpan _defaultExpiry = TimeSpan.FromMinutes(30);

        public RedisSessionService(string connectionString)
        {
            var options = ConfigurationOptions.Parse(connectionString);
            options.AbortOnConnectFail = false;
            options.ConnectTimeout = 5000;
            options.SyncTimeout = 5000;
            
            _redis = ConnectionMultiplexer.Connect(options);
            _database = _redis.GetDatabase();
        }

        /// <summary>
        /// Stores a session value in Redis with automatic expiration.
        /// </summary>
        public async Task SetAsync<T>(string sessionId, string key, T value, TimeSpan? expiry = null)
        {
            var redisKey = $"session:{sessionId}:{key}";
            var serialized = JsonConvert.SerializeObject(value);
            await _database.StringSetAsync(redisKey, serialized, expiry ?? _defaultExpiry);
        }

        /// <summary>
        /// Retrieves a session value from Redis.
        /// </summary>
        public async Task<T> GetAsync<T>(string sessionId, string key)
        {
            var redisKey = $"session:{sessionId}:{key}";
            var value = await _database.StringGetAsync(redisKey);
            
            if (value.IsNullOrEmpty)
                return default(T);

            return JsonConvert.DeserializeObject<T>(value);
        }

        /// <summary>
        /// Removes a session value from Redis.
        /// </summary>
        public async Task RemoveAsync(string sessionId, string key)
        {
            var redisKey = $"session:{sessionId}:{key}";
            await _database.KeyDeleteAsync(redisKey);
        }

        /// <summary>
        /// Clears all session data for a given session ID.
        /// </summary>
        public async Task ClearSessionAsync(string sessionId)
        {
            var pattern = $"session:{sessionId}:*";
            var server = _redis.GetServer(_redis.GetEndPoints()[0]);
            
            await foreach (var key in server.KeysAsync(pattern: pattern))
            {
                await _database.KeyDeleteAsync(key);
            }
        }

        /// <summary>
        /// Stores a value in distributed cache (not session-specific).
        /// </summary>
        public async Task SetCacheAsync<T>(string key, T value, TimeSpan? expiry = null)
        {
            var redisKey = $"cache:{key}";
            var serialized = JsonConvert.SerializeObject(value);
            await _database.StringSetAsync(redisKey, serialized, expiry ?? TimeSpan.FromHours(1));
        }

        /// <summary>
        /// Retrieves a value from distributed cache.
        /// </summary>
        public async Task<T> GetCacheAsync<T>(string key)
        {
            var redisKey = $"cache:{key}";
            var value = await _database.StringGetAsync(redisKey);
            
            if (value.IsNullOrEmpty)
                return default(T);

            return JsonConvert.DeserializeObject<T>(value);
        }
    }
}
