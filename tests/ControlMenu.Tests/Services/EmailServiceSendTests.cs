using System.Text;
using ControlMenu.Services;
using ControlMenu.Tests.TestHelpers;
using MailKit.Net.Smtp;
using MimeKit;
using Moq;

namespace ControlMenu.Tests.Services;

/// <summary>Sends for real, to a mail server on this computer.</summary>
public class EmailServiceSendTests
{
    [Fact]
    public async Task SendAsync_HandsTheMessageOver_LoginAndAllThroughTls()
    {
        using var server = new LoopbackMailServer();
        var service = new TrustingEmailService(ConfigFor(server), server);

        var result = await AsyncSignal.ArrivesAsync(service.SendAsync("to@example.com", "Backup — done", "All 3 files are saved."));

        Assert.Equal((true, null), result);
        Assert.Equal(["EHLO", "STARTTLS"], server.Commands.Where(c => !c.Encrypted).Select(c => c.Command.Split(' ')[0]));
        Assert.Equal(["EHLO", "AUTH", "MAIL", "RCPT", "DATA", "QUIT"], server.Commands.Where(c => c.Encrypted).Select(c => c.Command.Split(' ')[0]));
        Assert.Contains(server.Commands, c => c.Command.StartsWith("MAIL FROM:<from@example.com>", StringComparison.Ordinal));
        Assert.Contains(server.Commands, c => c.Command.StartsWith("RCPT TO:<to@example.com>", StringComparison.Ordinal));

        using var message = MimeMessage.Load(new MemoryStream(Encoding.UTF8.GetBytes(server.Message!)));
        Assert.Equal("from@example.com", message.From.ToString());
        Assert.Equal("to@example.com", message.To.ToString());
        Assert.Equal("Backup — done", message.Subject);
        Assert.Equal("All 3 files are saved.", message.TextBody?.TrimEnd());
    }

    [Fact]
    public async Task SendAsync_ACertificateNobodyVouchesFor_IsRefusedBeforeTheLogin()
    {
        using var server = new LoopbackMailServer();
        var service = new EmailService(ConfigFor(server));

        var (success, error) = await AsyncSignal.ArrivesAsync(service.SendAsync("to@example.com", "Backup", "Done."));

        Assert.False(success);
        Assert.False(string.IsNullOrWhiteSpace(error));
        Assert.Equal(["EHLO", "STARTTLS"], server.Commands.Select(c => c.Command.Split(' ')[0]));
        Assert.Null(server.Message);
    }

    private static IConfigurationService ConfigFor(LoopbackMailServer server)
    {
        var config = new Mock<IConfigurationService>();
        config.Setup(c => c.GetSettingAsync("smtp-server", null)).ReturnsAsync("127.0.0.1");
        config.Setup(c => c.GetSettingAsync("smtp-port", null)).ReturnsAsync($"{server.Port}");
        config.Setup(c => c.GetSettingAsync("smtp-username", null)).ReturnsAsync("user");
        config.Setup(c => c.GetSecretAsync("smtp-password", null)).ReturnsAsync("not a real password");
        config.Setup(c => c.GetSettingAsync("smtp-from-email", null)).ReturnsAsync("from@example.com");
        return config.Object;
    }

    /// <summary>The mailer as it is, but it also trusts the certificate of the test's own server.</summary>
    private sealed class TrustingEmailService(IConfigurationService config, LoopbackMailServer server) : EmailService(config)
    {
        internal override SmtpClient CreateClient()
        {
            var client = base.CreateClient();
            client.ServerCertificateValidationCallback = (_, certificate, _, _) =>
                certificate?.GetCertHashString() == server.Certificate.GetCertHashString();
            return client;
        }
    }
}
