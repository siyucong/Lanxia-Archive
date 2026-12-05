namespace DeepArc.Core.Text;

/// <summary>
/// Scores how much a decoded string "looks like real text" in a given script.
///
/// Why this exists: a pure statistical detector is not good enough for ZIP entry
/// names, which are short. Measured on real fixtures, chardet reported GBK bytes
/// as koi8-r (20% confidence) and gave no confident match at all for Big5. And a
/// bare "did it decode?" test is worse, because GB18030 accepts nearly any byte
/// pair and therefore always "succeeds".
///
/// So instead of asking "what encoding is this?", we ask "which candidate codec
/// produces text that looks like actual language?" and let the score decide.
///
/// NOTE: the tables below are a compact stand-in for a real character-frequency
/// model. They are enough to separate common characters from mojibake, and they
/// are intentionally easy to replace with a proper n-gram table later.
/// </summary>
internal static class NameScorer
{
    // Most frequent characters per language family.
    private const string CommonSimplified =
        "的一是不了人我在有他这中大来上国个到说们为子和你地出道也时年得就那要下以生会自着去之过家学对可里后小么心多天而能好都然没日于起还发成事只作当想看文无开手十用主行方又如前所本见经头面公同三已老从动两长知民样现分将外但身些与高意进把法此实回二理美点月明其种声全工己话儿者向情部正名定女问力机给等几很业最间新什打便位因重被走电四第门相次东政海口使教西再平真听世气信北少关并内数文件测试简体中文夹内容密码压缩解软病毒预览格式图片视频音乐文档下载安装目录备份源码工程笔记教程资料合集";

    private const string CommonTraditional =
        "的一是不了人我在有他這中大來上國個到說們為子和你地出道也時年得就那要下以生會自著去之過家學對可裡後小麼心多天而能好都然沒日於起還發成事只作當想看文無開手十用主行方又如前所本見經頭面公同三已老從動兩長知民樣現分將外但身些與高意進把法此實回二理美點月明其種聲全工己話兒者向情部正名定女問力機給等幾很業最間新什打便位因重被走電四第門相次東政海口使教西再平真聽世氣信北少關並內數檔案測試繁體中文夾內容密碼壓縮解軟病毒預覽格式圖片視頻音樂文檔下載安裝目錄備份源碼工程筆記教程資料合集";

    private const string CommonJapanese =
        "のいるはをにがとでてしなれからもすこととしてあるいうこれそのためようまたものというへのでまでですますだないたっ日本語テストファイルフォルダ内容名前文字圧縮解凍暗号化画像動画音楽文書説明書設定確認最新版完全版追加修正";

    private const string CommonKorean =
        "이다는의에를과로한다고에서있지하여되기수등들그저것우리하지압축해제비밀번호파일폴더내용이름";

    /// <summary>Characters we expect in a filename. Presence is strong positive evidence.</summary>
    private static readonly bool[] CommonCharacters = CreateCommonCharacterTable();

    private static bool[] CreateCommonCharacterTable()
    {
        var table = new bool[char.MaxValue + 1];
        foreach (char character in CommonSimplified + CommonTraditional + CommonJapanese + CommonKorean)
            table[character] = true;
        return table;
    }

    /// <summary>Score per character, roughly in [-20, +7]; averaged over the string.</summary>
    public static double Score(string s)
    {
        if (string.IsNullOrEmpty(s)) return double.NegativeInfinity;

        double total = 0;
        int common = 0;

        foreach (char c in s)
        {
            total += c switch
            {
                >= ' ' and <= '~' => 1.0,                       // printable ASCII: always plausible
                >= '\u3040' and <= '\u309F' => 2.0,             // Hiragana
                >= '\u30A0' and <= '\u30FF' => 2.0,             // Katakana
                >= '\uAC00' and <= '\uD7A3' => 2.0,             // Hangul syllables
                >= '\u4E00' and <= '\u9FFF' => 1.0,             // CJK ideograph, base credit only
                >= '\uFF61' and <= '\uFF9F' => -2.0,            // half-width katakana: classic mojibake tell
                >= '\u0400' and <= '\u04FF' => -3.0,            // Cyrillic (koi8-r / cp1251 misdetections)
                >= '\u0370' and <= '\u03FF' => -3.0,            // Greek
                >= '\u0600' and <= '\u06FF' => -3.0,            // Arabic
                >= '\uE000' and <= '\uF8FF' => -5.0,            // private use area
                < ' ' => -20.0,                                  // control characters
                _ => 0.0,
            };

            if (CommonCharacters[c])
            {
                total += 5.0;                                    // strong positive evidence
                common++;
            }
            else if (c is >= '\u4E00' and <= '\u9FFF')
                total -= 1.5;                                    // obscure ideograph == suspicious
        }

        // Also reward the string containing common characters at all: a name that
        // is entirely obscure ideographs is far more likely mojibake than a name
        // that is short but uses everyday words.
        double coverage = common / (double)s.Length;
        return total / s.Length + coverage * 2.0;
    }
}
