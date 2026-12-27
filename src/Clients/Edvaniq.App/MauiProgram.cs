using Edvaniq.Client.Core;
using Edvaniq.Client.UI.Shell;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.Logging;

namespace Edvaniq.App;

public static class MauiProgram
{
	public static MauiApp CreateMauiApp()
	{
		var builder = MauiApp.CreateBuilder();
		builder.UseMauiApp<App>();

		builder.Services.AddMauiBlazorWebView();

		// Until the app gets its own configuration it asks the public web host, like the browser does.
		builder.Services.AddSingleton<IBackendStatus>(new HttpBackendStatus(new HttpClient
		{
			BaseAddress = new Uri("https://edvaniq.nullradix.de/"),
			Timeout = TimeSpan.FromSeconds(5),
		}));

		// Login, ping, the learning material and the quiz share one handler, so they carry the session cookie of the login. The host answers within
		// 9 seconds, its wait for a token or for Identity included, with an error of its own if need be. Every call under /api goes past the watch.
		var host = new Uri("https://edvaniq.nullradix.de/");
		var cookies = new HttpClientHandler();
		SessionWatchHandler Watch(IServiceProvider services) =>
			new(services.GetRequiredService<SessionWatch>()) { InnerHandler = cookies };

		// The timeout belongs to the limit, it starts after the wait for a place
		builder.Services.AddScoped<CallLimit>();
		HttpClient Watched(IServiceProvider services) =>
			new(new CallLimitHandler(services.GetRequiredService<CallLimit>()) { InnerHandler = Watch(services) }, disposeHandler: false)
			{
				BaseAddress = host,
				Timeout = Timeout.InfiniteTimeSpan,
			};

		// What a run-out login touches: the watch that notices it and the drafts that keep what was not sent.
		builder.Services.AddScoped<SessionWatch>();
		builder.Services.AddScoped<Drafts>();
		builder.Services.AddScoped<IPing>(services => new HttpPing(Watched(services)));
		builder.Services.AddSingleton<IWebSession>(new HttpWebSession(new HttpClient(cookies, disposeHandler: false)
		{
			BaseAddress = host,
			Timeout = TimeSpan.FromSeconds(20),
		}));
		builder.Services.AddScoped<ILearningMaterial>(services =>
		{
			var files = new HttpClient(Watch(services), disposeHandler: false) { BaseAddress = host, Timeout = HttpLearningMaterial.FileTimeout };
			return new HttpLearningMaterial(Watched(services), files);
		});
		builder.Services.AddScoped<IMaterialQuota>(services => new HttpMaterialQuota(Watched(services)));
		builder.Services.AddScoped<ITopicDirectory>(services => new HttpTopicDirectory(Watched(services)));
		builder.Services.AddScoped<IQuiz>(services => new HttpQuiz(Watched(services)));
		builder.Services.AddScoped<IBlockQuiz>(services => new HttpQuiz(Watched(services)));
		builder.Services.AddScoped<ICheckQuestions>(services => new HttpQuiz(Watched(services)));
		builder.Services.AddScoped<ISources>(services => new HttpSources(Watched(services)));
		builder.Services.AddScoped<ITopicSummaries>(services => new HttpTopicSummaries(Watched(services)));
		builder.Services.AddScoped<ICardRequests>(services => new HttpCardRequests(Watched(services)));
		builder.Services.AddScoped<ITodayPlan>(services => new HttpTodayPlan(Watched(services)));
		builder.Services.AddScoped<IWeekPlan>(services => new HttpWeekPlan(Watched(services)));
		builder.Services.AddScoped<ILearningGoals>(services => new HttpLearningGoals(Watched(services)));
		builder.Services.AddScoped<ITopicEntries>(services => new HttpTopicEntries(Watched(services)));
		builder.Services.AddScoped<ITopicOutlines>(services => new HttpTopicOutlines(Watched(services)));
		builder.Services.AddScoped<IDemo>(services => new HttpDemo(Watched(services)));
		builder.Services.AddScoped<ICards>(services => new HttpCards(Watched(services)));
		builder.Services.AddScoped<IDailyBudget>(services => new HttpDailyBudget(Watched(services)));
		builder.Services.AddScoped<IPasswordChange>(services => new HttpPasswordChange(Watched(services)));
		builder.Services.AddScoped<IAccountDeletion>(services => new HttpAccountDeletion(Watched(services)));
		builder.Services.AddScoped<AccountDeletionFlow>();
		builder.Services.AddScoped<IAccountProfile>(services => new HttpAccountProfile(Watched(services)));
		builder.Services.AddScoped<ILearningProgress>(services => new HttpLearningProgress(Watched(services)));
		builder.Services.AddScoped<IHomeStatistics>(services => new HttpHomeStatistics(Watched(services)));
		builder.Services.AddScoped<ISelfAssessments>(services => new HttpSelfAssessments(Watched(services)));
		builder.Services.AddScoped<IPlacementQuiz>(services => new HttpPlacementQuiz(Watched(services)));
		builder.Services.AddScoped<ISessionResults>(services => new HttpSessionResults(Watched(services)));
		builder.Services.AddScoped<ISessions>(services => new HttpSessions(Watched(services)));
		builder.Services.AddScoped<IAccountConfirmations>(services => new HttpAccountConfirmations(Watched(services)));
		builder.Services.AddScoped<IRegistration>(services => new HttpRegistration(Watched(services)));
		builder.Services.AddScoped<IPasswordReset>(services => new HttpPasswordReset(Watched(services)));

		builder.Services.AddSingleton<WindowReturnSignal>();
		builder.Services.AddSingleton<IReturnSignal>(services => services.GetRequiredService<WindowReturnSignal>());

		builder.Services.AddAuthorizationCore();
		builder.Services.AddCascadingAuthenticationState();
		builder.Services.AddScoped<AuthenticationStateProvider, SessionAuthenticationState>();
		builder.Services.AddScoped(services => new AnswerSync(services.GetRequiredService<ILearningProgress>(), services.GetRequiredService<AuthenticationStateProvider>()));

#if DEBUG
		builder.Services.AddBlazorWebViewDeveloperTools();
		builder.Logging.AddDebug();
#endif

		return builder.Build();
	}
}
