using System.Text;

namespace DeskNotifier.Core.Tests;

public class LongSecretStoreTests
{
    private const string Name = "connection/mail/signIn@1234";

    private readonly TestSecretStore _inner = new();
    private readonly LongSecretStore _secrets;

    public LongSecretStoreTests() => _secrets = new LongSecretStore(_inner);

    // 一般的密碼存的樣子不能變，不然更新之後以前存的都讀不到，退回舊版也讀不到
    [Fact]
    public void ShortSecrets_AreStoredAsBefore()
    {
        _secrets.Write(Name, "密碼 1234");

        Assert.Equal([Name], _inner.Names);
        Assert.Equal("密碼 1234", _inner.Read(Name));
        Assert.Equal("密碼 1234", _secrets.Read(Name));
        Assert.Null(_secrets.Read("connection/mail/other@1"));
    }

    [Theory, InlineData(2400), InlineData(2401), InlineData(10_000)]
    public void LongSecrets_ComeBackWhole_AndEachPartFits(int length)
    {
        var secret = string.Concat(Enumerable.Range(0, length).Select(i => (char)('a' + i % 26)));

        _secrets.Write(Name, secret);

        Assert.Equal(secret, _secrets.Read(Name));
        Assert.All(_inner.Names, name => Assert.True(Encoding.UTF8.GetByteCount(_inner.Read(name)!) <= 2560));
        Assert.Equal(length > 2400, _inner.Names.Count > 1);
    }

    // 中文一個字 3 bytes，emoji 是兩個 char，不能切成一半
    [Fact]
    public void LongSecrets_AreNotCutInsideALetter()
    {
        var secret = "a" + string.Concat(Enumerable.Repeat("密😀", 1500));
        _secrets.Write(Name, secret);
        Assert.Equal(secret, _secrets.Read(Name));
        Assert.All(_inner.Names, name => Assert.True(Encoding.UTF8.GetByteCount(_inner.Read(name)!) <= 2560));
    }

    [Fact]
    public void Rewriting_LeavesNothingBehind()
    {
        _secrets.Write(Name, new string('a', 9000));
        _secrets.Write(Name, new string('b', 5000));
        Assert.Equal(new string('b', 5000), _secrets.Read(Name));
        var parts = _inner.Names.Count;

        _secrets.Write(Name, new string('c', 5000));
        Assert.Equal(parts, _inner.Names.Count);

        _secrets.Write(Name, "short");
        Assert.Equal([Name], _inner.Names);
        Assert.Equal("short", _secrets.Read(Name));
    }

    // 換新的登入資料寫到一半當掉，舊的還要讀得到
    [Fact]
    public void WritingFailsHalfway_KeepsTheOldOne()
    {
        _secrets.Write(Name, new string('a', 6000));
        var written = 0;
        _inner.FailsToWrite = _ => ++written == 2;

        Assert.Throws<IOException>(() => _secrets.Write(Name, new string('b', 6000)));

        Assert.Equal(new string('a', 6000), _secrets.Read(Name));
    }

    [Fact]
    public void MissingPart_CountsAsNotSaved()
    {
        _secrets.Write(Name, new string('a', 6000));
        _inner.Delete(_inner.Names.First(n => n != Name));
        Assert.Null(_secrets.Read(Name));
    }

    [Fact]
    public void Deleting_RemovesEveryPart()
    {
        _secrets.Write(Name, new string('a', 6000));
        _secrets.Write(Name + "5", new string('b', 6000));

        _secrets.Delete(Name);

        Assert.Null(_secrets.Read(Name));
        Assert.Equal(new string('b', 6000), _secrets.Read(Name + "5"));
        _secrets.DeleteStartingWith("connection/mail/");
        Assert.Empty(_inner.Names);
    }

    // 使用者的密碼剛好長得像記號也要原樣回來
    [Fact]
    public void SecretThatLooksLikeAMark_ComesBack()
    {
        _secrets.Write(Name, new string('a', 6000));
        var mark = _inner.Read(Name)!;

        _secrets.Write("connection/mail/password@1", mark);

        Assert.Equal(mark, _secrets.Read("connection/mail/password@1"));
    }
}
