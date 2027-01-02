namespace KotobaSenpai.Core.Anki;

/// <summary>Built-in recommended KotobaSenpai note type template for one-click Anki setup.</summary>
public static class KotobaSenpaiAnkiTemplate
{
    public const string ModelName = "KotobaSenpai";
    public const string CardTemplateName = "Recognition";

    public const string WordField = "Word";
    public const string ReadingField = "Reading";
    public const string PitchField = "Pitch";
    public const string SentenceField = "Sentence";
    public const string MeaningField = "Meaning";
    public const string PictureField = "Picture";
    public const string WordAudioField = "WordAudio";
    public const string SentenceAudioField = "SentenceAudio";

    public static IReadOnlyList<string> Fields { get; } =
    [
        WordField,
        ReadingField,
        PitchField,
        SentenceField,
        MeaningField,
        PictureField,
        WordAudioField,
        SentenceAudioField,
    ];

    public const string FrontTemplate = """
        <div class="ks-card ks-front">
          <div class="ks-word">{{Word}}</div>
          {{#Sentence}}
          <div class="ks-sentence">{{Sentence}}</div>
          {{/Sentence}}
          {{#Picture}}
          <div class="ks-picture">{{Picture}}</div>
          {{/Picture}}
        </div>
        """;

    public const string BackTemplate = """
        {{FrontSide}}
        <hr id="answer">
        <div class="ks-card ks-back">
          {{#Reading}}
          <div class="ks-reading">{{Reading}}</div>
          {{/Reading}}
          {{#Pitch}}
          <div class="ks-pitch">{{Pitch}}</div>
          {{/Pitch}}
          {{#Meaning}}
          <div class="ks-meaning">{{Meaning}}</div>
          {{/Meaning}}
          {{#WordAudio}}
          <div class="ks-audio">{{WordAudio}}</div>
          {{/WordAudio}}
          {{#SentenceAudio}}
          <div class="ks-audio">{{SentenceAudio}}</div>
          {{/SentenceAudio}}
        </div>
        """;

    public const string Css = """
        .card {
          font-family: "Yu Gothic UI", "Hiragino Sans", "Noto Sans JP", "Meiryo", sans-serif;
          font-size: 20px;
          line-height: 1.5;
          text-align: center;
          color: #1f2328;
          background-color: #ffffff;
          margin: 0;
          padding: 20px;
        }
        .ks-card {
          max-width: 680px;
          margin: 0 auto;
        }
        .ks-word {
          font-size: 2.2em;
          font-weight: 600;
          letter-spacing: 0.02em;
          margin-bottom: 12px;
        }
        .ks-sentence {
          font-size: 1em;
          color: #3d444d;
          margin: 12px 0;
        }
        .ks-picture img {
          max-width: 100%;
          max-height: 300px;
          height: auto;
          border-radius: 6px;
          margin-top: 12px;
        }
        .ks-reading {
          font-size: 1.35em;
          color: #0969da;
          margin-bottom: 6px;
        }
        .ks-pitch {
          font-size: 0.9em;
          color: #59636e;
          margin-bottom: 12px;
        }
        .ks-meaning {
          font-size: 1.05em;
          text-align: left;
          white-space: pre-line;
          margin-top: 8px;
        }
        .ks-audio {
          margin-top: 10px;
        }
        hr#answer {
          border: none;
          border-top: 1px solid #d1d9e0;
          margin: 20px auto;
          max-width: 680px;
        }
        .card.nightMode,
        .card.night_mode,
        .nightMode .card,
        .night_mode .card {
          color: #e6edf3;
          background-color: #1e1e1e;
        }
        .nightMode .ks-sentence,
        .night_mode .ks-sentence {
          color: #c9d1d9;
        }
        .nightMode .ks-reading,
        .night_mode .ks-reading {
          color: #79c0ff;
        }
        .nightMode .ks-pitch,
        .night_mode .ks-pitch {
          color: #9da7b3;
        }
        .nightMode hr#answer,
        .night_mode hr#answer {
          border-top-color: #3d444d;
        }
        """;

    public static AnkiModelCreationPayload CreatePayload()
        => new(
            ModelName,
            Fields,
            Css,
            [new AnkiCardTemplateDefinition(CardTemplateName, FrontTemplate, BackTemplate)],
            IsCloze: false);
}
