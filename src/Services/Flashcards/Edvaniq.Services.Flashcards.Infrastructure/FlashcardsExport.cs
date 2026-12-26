using Edvaniq.BuildingBlocks.Infrastructure.Export;
using Edvaniq.Services.Flashcards.Domain;

namespace Edvaniq.Services.Flashcards.Infrastructure;

internal sealed class FlashcardsExport : ExportPlan
{
    public FlashcardsExport()
    {
        Table<Card>("Karteikarten");
        Table<Answer>("Bewertete Karten");
        Table<KnownTopic>("Themen, zu denen Karten gehören");
        Table<TopicsSnapshot>("Letzter Stand der Themen je Lernziel");
        Table<ReportDecision>("Entscheidungen zu deinen Meldungen");
        Table<DeletedDocument>("Gelöschte Dokumente");
        Table<DeletedTopic>("Gelöschte Themen");

        AiTextWhere<Card>(card => card.Origin != CardOrigin.Own, nameof(Card.Front), nameof(Card.Back), nameof(Card.Explanation));
    }
}