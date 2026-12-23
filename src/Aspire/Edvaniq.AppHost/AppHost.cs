using Edvaniq.AppHost;

var builder = DistributedApplication.CreateBuilder(args);

// Database server
var mysql = builder.AddMySql("mysql")
    .WithDataVolume()
    .WithLifetime(ContainerLifetime.Persistent)
    .WithPhpMyAdmin();

// Message broker for the integration events: NATS with JetStream. A service gets its address as ConnectionStrings:nats
// (WithMessaging), and without it runs without a broker. The image is the one of the tests and the server
// (NatsImageTests), alpine because the server's health check needs wget.
var nats = builder.AddNats("nats")
    .WithImageTag("2.15-alpine")
    .WithJetStream()
    .WithDataVolume();

// Databases (one per service, each with its own user)
var identityDb = mysql.AddServiceDatabase("identity");
var planningDb = mysql.AddServiceDatabase("planning");
var contentDb = mysql.AddServiceDatabase("content");
var knowledgeDb = mysql.AddServiceDatabase("knowledge");
var assessmentDb = mysql.AddServiceDatabase("assessment");
var flashcardsDb = mysql.AddServiceDatabase("flashcards");
var learningEngineDb = mysql.AddServiceDatabase("learningengine");
var tutorDb = mysql.AddServiceDatabase("tutor");
var gamificationDb = mysql.AddServiceDatabase("gamification");
var analyticsDb = mysql.AddServiceDatabase("analytics");
var notificationsDb = mysql.AddServiceDatabase("notifications");

// Migrations (one step per service from the template, its API waits until it has finished)
var identityMigrate = builder.AddMigration<Projects.Edvaniq_Services_Identity_Api>("identity-migrate", identityDb);
var planningMigrate = builder.AddMigration<Projects.Edvaniq_Services_Planning_Api>("planning-migrate", planningDb);
var contentMigrate = builder.AddMigration<Projects.Edvaniq_Services_Content_Api>("content-migrate", contentDb);
var knowledgeMigrate = builder.AddMigration<Projects.Edvaniq_Services_Knowledge_Api>("knowledge-migrate", knowledgeDb);
var assessmentMigrate = builder.AddMigration<Projects.Edvaniq_Services_Assessment_Api>("assessment-migrate", assessmentDb);
var flashcardsMigrate = builder.AddMigration<Projects.Edvaniq_Services_Flashcards_Api>("flashcards-migrate", flashcardsDb);
var learningEngineMigrate = builder.AddMigration<Projects.Edvaniq_Services_LearningEngine_Api>("learningengine-migrate", learningEngineDb);

// Token issuer: Identity signs the tokens, every service checks them with the public key it gets from Identity
var signingKey = builder.AddSigningKey("identity-signing-key");
var webClientSecret = builder.AddClientSecret("web-client-secret");
var contentClientSecret = builder.AddClientSecret("content-client-secret");
var knowledgeClientSecret = builder.AddClientSecret("knowledge-client-secret");
var identityApi = builder.AddProject<Projects.Edvaniq_Services_Identity_Api>("identity-api")
    .WithDatabase(identityDb)
    .WaitForCompletion(identityMigrate)
    .WithTokenIssuer(signingKey, webClientSecret)
    .WithEnvironment("Tokens__Clients__content__Secret", contentClientSecret)
    .WithEnvironment("Tokens__Clients__knowledge__Secret", knowledgeClientSecret)
    .WithMessaging(nats);

// Services
var planningApi = AddService<Projects.Edvaniq_Services_Planning_Api>("planning-api", planningDb)
    .WaitForCompletion(planningMigrate)
    .WithMessaging(nats);
// Uploaded files, one directory for the API that writes and the worker that reads.
var contentFiles = Path.Combine(builder.AppHostDirectory, ".data", "content-files");
var contentApi = AddService<Projects.Edvaniq_Services_Content_Api>("content-api", contentDb)
    .WaitForCompletion(contentMigrate)
    .WithMessaging(nats)
    .WithReference(identityApi)
    .WithReference(planningApi)
    .WithEnvironment("InternalToken__ClientSecret", contentClientSecret)
    .WithEnvironment("FileStorage__Directory", contentFiles);
var knowledgeApi = AddService<Projects.Edvaniq_Services_Knowledge_Api>("knowledge-api", knowledgeDb)
    .WaitForCompletion(knowledgeMigrate)
    .WithMessaging(nats)
    .WithReference(identityApi)
    .WithReference(planningApi)
    .WithEnvironment("InternalToken__ClientSecret", knowledgeClientSecret);

// Content asks Knowledge for the sections of a topic when a summary is requested (#344).
contentApi.WithReference(knowledgeApi);
var assessmentApi = AddService<Projects.Edvaniq_Services_Assessment_Api>("assessment-api", assessmentDb)
    .WaitForCompletion(assessmentMigrate)
    .WithMessaging(nats);
var flashcardsApi = AddService<Projects.Edvaniq_Services_Flashcards_Api>("flashcards-api", flashcardsDb)
    .WaitForCompletion(flashcardsMigrate)
    .WithMessaging(nats)
    .WithReference(knowledgeApi)
    .WithReference(assessmentApi)
    .WithReference(planningApi);
var learningEngineApi = AddService<Projects.Edvaniq_Services_LearningEngine_Api>("learningengine-api", learningEngineDb)
    .WaitForCompletion(learningEngineMigrate)
    .WithMessaging(nats);
planningApi.WithReference(learningEngineApi);
assessmentApi.WithReference(learningEngineApi);
flashcardsApi.WithReference(learningEngineApi);
planningApi.WithReference(assessmentApi);
planningApi.WithReference(flashcardsApi);

// Identity asks every service with user data whether it has deleted an account (#535).
identityApi
    .WithReference(planningApi)
    .WithReference(contentApi)
    .WithReference(knowledgeApi)
    .WithReference(assessmentApi)
    .WithReference(flashcardsApi)
    .WithReference(learningEngineApi);
var tutorApi = AddService<Projects.Edvaniq_Services_Tutor_Api>("tutor-api", tutorDb);
var gamificationApi = AddService<Projects.Edvaniq_Services_Gamification_Api>("gamification-api", gamificationDb);
var analyticsApi = AddService<Projects.Edvaniq_Services_Analytics_Api>("analytics-api", analyticsDb);
var notificationsApi = AddService<Projects.Edvaniq_Services_Notifications_Api>("notifications-api", notificationsDb);

// Workers (share the database of their service)
AddService<Projects.Edvaniq_Services_Content_Worker>("content-worker", contentDb)
    .WaitForCompletion(contentMigrate)
    .WithMessaging(nats)
    .WithReference(identityApi)
    .WithReference(knowledgeApi)
    .WithReference(planningApi)
    .WithEnvironment("InternalToken__ClientSecret", contentClientSecret)
    .WithEnvironment("FileStorage__Directory", contentFiles);
AddService<Projects.Edvaniq_Services_Notifications_Worker>("notifications-worker", notificationsDb);

// Gateway
var gateway = builder.AddProject<Projects.Edvaniq_Gateway>("gateway")
    .WithExternalHttpEndpoints()
    .WithTokenValidation(identityApi)
    .WithReference(identityApi)
    .WithReference(planningApi)
    .WithReference(contentApi)
    .WithReference(knowledgeApi)
    .WithReference(assessmentApi)
    .WithReference(flashcardsApi)
    .WithReference(learningEngineApi)
    .WithReference(tutorApi)
    .WithReference(gamificationApi)
    .WithReference(analyticsApi)
    .WithReference(notificationsApi);

// Frontend, over HTTPS like on the server, the Secure cookies need it
var web = builder.AddProject<Projects.Edvaniq_Web>("web", launchProfileName: "https")
    .WithExternalHttpEndpoints()
    .WithReference(gateway)
    .WithEnvironment("BackendToken__ClientSecret", webClientSecret);

// Identity's mails link to the web app. Locally they are only kept in memory (#248), no mail leaves the machine.
identityApi
    .WithEnvironment("Mail__Provider", "Recording")
    .WithEnvironment("Mail__PublicBaseUrl", web.GetEndpoint("https"));

builder.Build().Run();

IResourceBuilder<ProjectResource> AddService<TProject>(string name, ServiceDatabase database)
    where TProject : IProjectMetadata, new() =>
    builder.AddProject<TProject>(name)
        .WithDatabase(database)
        .WithTokenValidation(identityApi);