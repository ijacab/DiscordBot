using Common.Helpers;
using Common.Models;
using Common.Services;
using Discord;
using Discord.WebSocket;
using DiscordBot.Games;
using DiscordBot.Games.Managers;
using DiscordBot.Installers;
using DiscordBot.Managers;
using DiscordBot.Models;
using DiscordBot.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Net.Http.Headers;
using WebAlerter;

namespace DiscordBot
{
    public class Startup
    {
        /// <summary>
        /// Discord.Net 3 sends only unprivileged intents by default. Commands need the message text, and
        /// GetUser / DownloadUsersAsync need the member list. Both intents are privileged and must also be
        /// switched on in the Developer Portal (Bot page), or Discord refuses the connection.
        /// </summary>
        public static DiscordSocketConfig CreateDiscordConfig() => new DiscordSocketConfig()
        {
            AlwaysDownloadUsers = true,
            GatewayIntents = GatewayIntents.AllUnprivileged
                | GatewayIntents.MessageContent
                | GatewayIntents.GuildMembers
        };

        public void ConfigureServices(IServiceCollection services)
        {
            services.AddHttpsRedirection(options => { options.HttpsPort = 443; });

            var config = new ConfigurationBuilder()
                .AddJsonFile("appsettings.json", optional: false, reloadOnChange: true)
                .AddEnvironmentVariables()
                .Build();

            var appSettings = config.GetSection("AppSettings").Get<AppSettings>();
            services.AddSingleton<AppSettings>(appSettings);

            services.AddSingleton<DiscordSocketClient>(sp => new DiscordSocketClient(CreateDiscordConfig()));
            services.AddTransient<MappingService>();
            services.AddTransient<ReminderService>();
            services.AddSingleton<CoinService>();
            services.AddSingleton<StockService>();
            services.AddSingleton<RaffleService>();
            services.AddSingleton<RaidService>();
            services.AddSingleton<PropertyService>();
            services.AddSingleton<DebtService>();
            services.AddSingleton<StockThreadService>();
            services.AddSingleton<CommandManager>();
            services.AddSingleton<MessageHandler>();
            services.AddSingleton<HangWatchdog>();
            services.AddTransient<StrawmanChecker>();
            services.AddSingleton<BlackjackManager>();
            services.AddSingleton<DuckRaceManager>();
            services.AddSingleton<HeistManager>();
            services.AddSingleton<GangFightManager>();
            services.AddSingleton<SlotMachineManager>();
            services.AddSingleton<RouletteManager>();
            services.AddSingleton<CrashManager>();
            services.AddSingleton<GtaManager>();
            services.AddScoped<DuckDuckGoService>(_ => new DuckDuckGoService());
            services.AddSingleton<BetManager>();
            services.AddSingleton<LocalFileService>();
            services.AddSingleton<GPTService>();
            services.AddSingleton<OllamaInstaller>();
            services.AddSingleton<ConvoService>();
            services.AddSingleton<ConvoCorpusService>();
            services.AddTransient<BanService>();

            services.AddControllers();
            services.AddCors(options =>
            {
                options.AddPolicy("CorsPolicy",
                    builder => builder.AllowAnyOrigin()
                    .AllowAnyMethod()
                    .AllowAnyHeader());
            });


            services.Configure<ForwardedHeadersOptions>(options =>
            {
                options.ForwardedHeaders = ForwardedHeaders.XForwardedFor |
                                           ForwardedHeaders.XForwardedProto;
                options.KnownNetworks.Clear();
                options.KnownProxies.Clear();


            });

            services.AddTransient<GistSettings>(sp =>
            {
                var settings = new GistSettings();
                settings.UserName = EnvironmentHelper.GetEnvironmentVariable("GITHUB_USERNAME", false);
                settings.Id = EnvironmentHelper.GetEnvironmentVariable("GITHUB_GIST_ID", false);
                return settings;
            });

            services.AddHttpClient<GistService>(h =>
            {
                h.DefaultRequestHeaders.Add("Accept", "application/vnd.github.v3+json");
                h.DefaultRequestHeaders.Add("User-Agent", "Pepsi-Dog-Bot");
                h.DefaultRequestHeaders.Add("Authorization", $"token { EnvironmentHelper.GetEnvironmentVariable("GITHUB_PAT_TOKEN", false)}");
            });

            services.AddHttpClient<StrawmanChecker>(h =>
            {
                h.DefaultRequestHeaders.Add("Accept", "application/vnd.github.v3+json");
                h.DefaultRequestHeaders.Add("User-Agent", "Pepsi-Dog-Bot-2");
                h.DefaultRequestHeaders.Add("Authorization", $"token { EnvironmentHelper.GetEnvironmentVariable("GITHUB_PAT_TOKEN", false)}");
            });

            services.AddHttpClient<FaceService>(h =>
            {
                h.BaseAddress = new Uri(@"https://thispersondoesnotexist.com");
                h.Timeout = TimeSpan.FromSeconds(15); //faces are fetched one after another, so a hung site mustn't hold a pack for minutes
                h.DefaultRequestHeaders.Add("User-Agent", "Pepsi-Dog-Bot-2");
            });

            services.AddHttpClient<TranslationService>(h =>
            {
                h.BaseAddress = new Uri(@"https://translate.googleapis.com/");
                h.DefaultRequestHeaders.Add("User-Agent", "Pepsi-Dog-Bot-2");
            });

            services.AddHostedService<ChatWorker>();
            //services.AddHostedService<WebAlerterWorker>();

        }

        public void Configure(IApplicationBuilder app)
        {
            app.UseForwardedHeaders();

            if (!string.IsNullOrEmpty(EnvironmentHelper.GetEnvironmentVariable("IS_HEROKU", false)))
            {
                Console.WriteLine("Use https redirection");
                app.UseHttpsRedirection();
            }


            app
                .UseRouting()
                .UseDefaultFiles()
                .UseStaticFiles()
                .UseCors("CorsPolicy")
                .UseEndpoints(endpoints =>
                {
                    endpoints.MapDefaultControllerRoute();
                });
        }
    }
}
