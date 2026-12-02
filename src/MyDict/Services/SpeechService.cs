using System.Globalization;
using System.Speech.Synthesis;

namespace MyDict.Services;

/// <summary>Offline pronunciation using the Windows built-in speech voices.</summary>
public sealed class SpeechService : IDisposable
{
    private SpeechSynthesizer? _synth;
    private bool _initFailed;

    public void Speak(string text)
    {
        var synth = GetSynth();
        if (synth == null) return;
        try
        {
            synth.SpeakAsyncCancelAll();
            synth.SpeakAsync(text);
        }
        catch { }
    }

    private SpeechSynthesizer? GetSynth()
    {
        if (_synth != null || _initFailed) return _synth;
        try
        {
            var synth = new SpeechSynthesizer();
            synth.SetOutputToDefaultAudioDevice();
            synth.Rate = -1;
            var voices = synth.GetInstalledVoices().Where(v => v.Enabled).Select(v => v.VoiceInfo).ToList();
            var english = voices.FirstOrDefault(v => v.Culture.Name.Equals("en-US", StringComparison.OrdinalIgnoreCase))
                          ?? voices.FirstOrDefault(v => v.Culture.TwoLetterISOLanguageName == "en");
            if (english != null) synth.SelectVoice(english.Name);
            else synth.SelectVoiceByHints(VoiceGender.NotSet, VoiceAge.NotSet, 0, new CultureInfo("en-US"));
            _synth = synth;
        }
        catch
        {
            _initFailed = true;
        }
        return _synth;
    }

    public void Dispose() => _synth?.Dispose();
}
