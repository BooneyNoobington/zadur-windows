using System.Runtime.InteropServices;
using Zadur.Core.Model;

namespace Zadur.App.Services;

/// <summary>
/// Native Windows Spell Checking API wrapper (ISpellCheckerFactory / ISpellChecker).
/// Creates an isolated ISpellChecker instance per open book so book-specific words and wiki names
/// are ignored only for this book without polluting the Windows user dictionary.
/// </summary>
public sealed class WindowsSpellChecker : IDisposable
{
    private ISpellCheckerFactory? _factory;
    private ISpellChecker? _checker;
    private HashSet<string> _allowed = new(StringComparer.Ordinal);
    private string _language;

    public string Language => _language;
    public bool IsAvailable => _checker is not null;

    public WindowsSpellChecker(string language)
    {
        _language = language;
        try
        {
            var factoryType = Type.GetTypeFromCLSID(new Guid("7AB36653-1796-484B-BDFA-E74F1DB7C1DC"));
            if (factoryType is not null)
                _factory = Activator.CreateInstance(factoryType) as ISpellCheckerFactory;
        }
        catch
        {
            _factory = null;
        }

        SetLanguage(language);
    }

    public List<string> AvailableLanguages()
    {
        var result = new List<string>();
        if (_factory is null) return result;
        try
        {
            _factory.get_SupportedLanguages(out var enumStr);
            if (enumStr is null) return result;
            var arr = new string[1];
            while (enumStr.Next(1, arr, IntPtr.Zero) == 0)
            {
                if (!string.IsNullOrEmpty(arr[0]))
                    result.Add(arr[0]);
            }
            Marshal.ReleaseComObject(enumStr);
        }
        catch { /* ignore */ }
        return result;
    }

    public void SetLanguage(string language)
    {
        ReleaseChecker();
        var available = AvailableLanguages();
        _language = SpellingRules.Dictionary(language, available);
        if (_factory is null) return;

        try
        {
            var bcp47 = _language.Replace('_', '-');
            _factory.IsSupported(bcp47, out var supported);
            if (supported == 0 && bcp47.StartsWith("de", StringComparison.OrdinalIgnoreCase))
            {
                bcp47 = "de-DE";
                _factory.IsSupported(bcp47, out supported);
            }
            if (supported != 0)
            {
                _factory.CreateSpellChecker(bcp47, out _checker);
                ApplyAllowedToChecker();
            }
        }
        catch
        {
            _checker = null;
        }
    }

    public void SetAllowed(IEnumerable<string> words)
    {
        _allowed = SpellingRules.AllowedForms(words);
        // Recreate checker cleanly so previously removed allowed words stop being ignored
        if (_factory is not null)
        {
            var lang = _language;
            SetLanguage(lang);
        }
    }

    public List<(TextRange Range, string Word)> Misspellings(string text)
    {
        if (_checker is null || string.IsNullOrEmpty(text))
            return [];

        var raw = new List<TextRange>();
        try
        {
            _checker.Check(text, out var errors);
            if (errors is null) return [];
            try
            {
                while (errors.Next(out var err) == 0 && err is not null)
                {
                    try
                    {
                        var start = (int)err.StartIndex;
                        var len = (int)err.Length;
                        if (len > 0 && start >= 0 && start + len <= text.Length)
                            raw.Add(new TextRange(start, len));
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(err);
                    }
                }
            }
            finally
            {
                Marshal.ReleaseComObject(errors);
            }
        }
        catch
        {
            return [];
        }

        return SpellingRules.FilterMisspellings(text, raw, _allowed);
    }

    public bool IsMisspelled(string word) => Misspellings(word).Count > 0;

    public List<SpellingHint> ApostropheHints(string text, ISet<string> names, ISet<string> allowed) =>
        SpellingRules.ApostropheHints(text, _language, names, allowed);

    public List<string> Guesses(string word, int max = 6)
    {
        var list = new List<string>();
        if (_checker is null || string.IsNullOrWhiteSpace(word)) return list;

        try
        {
            _checker.Suggest(word, out var enumStr);
            if (enumStr is null) return list;
            try
            {
                var arr = new string[1];
                while (list.Count < max && enumStr.Next(1, arr, IntPtr.Zero) == 0)
                {
                    if (!string.IsNullOrWhiteSpace(arr[0]))
                        list.Add(arr[0]);
                }
            }
            finally
            {
                Marshal.ReleaseComObject(enumStr);
            }
        }
        catch { /* ignore */ }
        return list;
    }

    /// <summary>
    /// Adds a word permanently to the Windows user dictionary (all apps on this PC).
    /// </summary>
    public void Learn(string word)
    {
        try { _checker?.Add(word); } catch { /* ignore */ }
    }

    private void ApplyAllowedToChecker()
    {
        if (_checker is null) return;
        foreach (var w in _allowed)
        {
            try { _checker.Ignore(w); } catch { /* ignore */ }
        }
    }

    private void ReleaseChecker()
    {
        if (_checker is not null)
        {
            try { Marshal.ReleaseComObject(_checker); } catch { /* ignore */ }
            _checker = null;
        }
    }

    public void Dispose()
    {
        ReleaseChecker();
        if (_factory is not null)
        {
            try { Marshal.ReleaseComObject(_factory); } catch { /* ignore */ }
            _factory = null;
        }
    }

    // -------------------------------------------------------------------------
    // COM Interop declarations for Windows Spell Checking API (spellcheck.h)

    [ComImport]
    [Guid("00000101-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEnumString
    {
        [PreserveSig]
        int Next(uint celt, [Out, MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.LPWStr, SizeParamIndex = 0)] string[] rgelt, IntPtr pceltFetched);
        [PreserveSig]
        int Skip(uint celt);
        void Reset();
        void Clone(out IEnumString ppenum);
    }

    [ComImport]
    [Guid("B7C82D61-FBE8-4B47-9B27-6C0D2E0DE0A3")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISpellingError
    {
        uint StartIndex { get; }
        uint Length { get; }
        uint CorrectiveAction { get; }
        [return: MarshalAs(UnmanagedType.LPWStr)]
        string Replacement();
    }

    [ComImport]
    [Guid("803E3BD4-2828-4410-8290-418D1D73C762")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEnumSpellingError
    {
        [PreserveSig]
        int Next([MarshalAs(UnmanagedType.Interface)] out ISpellingError? value);
    }

    [ComImport]
    [Guid("B6FD0B71-E2BC-4653-8D05-F197E412770B")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISpellChecker
    {
        [return: MarshalAs(UnmanagedType.LPWStr)]
        string get_LanguageTag();
        void Check([MarshalAs(UnmanagedType.LPWStr)] string text, out IEnumSpellingError value);
        void Suggest([MarshalAs(UnmanagedType.LPWStr)] string word, out IEnumString value);
        void Add([MarshalAs(UnmanagedType.LPWStr)] string word);
        void Ignore([MarshalAs(UnmanagedType.LPWStr)] string word);
        void AutoCorrect([MarshalAs(UnmanagedType.LPWStr)] string from, [MarshalAs(UnmanagedType.LPWStr)] string to);
        byte GetOptionValue([MarshalAs(UnmanagedType.LPWStr)] string optionId);
        void get_OptionIds(out IEnumString value);
        [return: MarshalAs(UnmanagedType.LPWStr)]
        string get_Id();
        [return: MarshalAs(UnmanagedType.LPWStr)]
        string get_LocalizedName();
        void add_SpellCheckerChanged(IntPtr handler, out uint eventCookie);
        void remove_SpellCheckerChanged(uint eventCookie);
        void GetOptionDescription([MarshalAs(UnmanagedType.LPWStr)] string optionId, out IntPtr value);
        void ComprehensiveCheck([MarshalAs(UnmanagedType.LPWStr)] string text, out IEnumSpellingError value);
    }

    [ComImport]
    [Guid("8E018A9D-2415-4677-BF08-794EA61F94BB")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISpellCheckerFactory
    {
        void get_SupportedLanguages(out IEnumString value);
        void IsSupported([MarshalAs(UnmanagedType.LPWStr)] string languageTag, out int value);
        void CreateSpellChecker([MarshalAs(UnmanagedType.LPWStr)] string languageTag, out ISpellChecker value);
    }
}
