using Common.Services;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace DiscordBot.Services
{
    public class MappingService
    {
        private const string _fileName = "mappings.json";
        private readonly GistService _gistService;

        private readonly ILogger<MappingService> _logger;

        public MappingService(GistService gistService, ILogger<MappingService> logger = null)
        {
            _gistService = gistService;
            _logger = logger;
        }

        /// <summary>The authors list is only a note about who added what: if it can't be read or saved, the command change that already went through still stands.</summary>
        private async Task BestEffort(Func<Task> work)
        {
            try { await work(); }
            catch (Exception ex) { _logger?.LogWarning(ex, "Couldn't update the custom command authors"); }
        }

        public async Task<Dictionary<string, string>> GetAll()
        {
            return await _gistService.GetContent<Dictionary<string, string>>(_fileName);
        }

        private const string _authorsFileName = "mapping_authors.json";

        /// <summary>Who added each custom command (command key to Discord user id). Commands added before this was recorded aren't in it.</summary>
        public async Task<Dictionary<string, ulong>> GetAuthors()
        {
            return await _gistService.GetContent<Dictionary<string, ulong>>(_authorsFileName);
        }

        private async Task SetAuthor(string key, ulong? authorId)
        {
            var authors = await GetAuthors();
            bool changed = authorId.HasValue ? !authors.TryGetValue(key, out ulong old) || old != authorId.Value : authors.Remove(key);
            if (authorId.HasValue) authors[key] = authorId.Value;
            if (changed) await _gistService.UpdateContent(_authorsFileName, JsonConvert.SerializeObject(authors));
        }

        public async Task Add(string key, string value, ulong authorId = 0)
        {
            var mappings = await GetAll();
            if (mappings.ContainsKey(key)) mappings.Remove(key);

            mappings.Add(key, value);
            string content = JsonConvert.SerializeObject(mappings);
            await _gistService.UpdateContent(_fileName, content);
            if (authorId != 0) await BestEffort(() => SetAuthor(key, authorId));
        }

        public async Task Remove(string key)
        {
            var mappings = await GetAll();
            mappings.Remove(key);

            string content = JsonConvert.SerializeObject(mappings);
            await _gistService.UpdateContent(_fileName, content);
            await BestEffort(() => SetAuthor(key, null));
        }

        public async Task ClearAll()
        {
            var content = JsonConvert.SerializeObject(new Dictionary<string, string>(StringComparer.InvariantCultureIgnoreCase));
            await _gistService.UpdateContent(_fileName, content);
            await BestEffort(() => _gistService.UpdateContent(_authorsFileName, JsonConvert.SerializeObject(new Dictionary<string, ulong>())));
        }
    }
}
