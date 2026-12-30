namespace IncidentRoom.Web.Accounts;

/// <summary>
/// <c>add-user --email a@example.com --name "Ada"</c>, with the password on standard input so it doesn't end up in
/// the shell's history. The only way to make an account.
/// </summary>
internal static class AddUserCommand
{
    public static async Task<int> RunAsync(
        IServiceProvider services, string[] args, TextReader input, TextWriter output, CancellationToken cancellationToken)
    {
        if (args is not ["add-user", "--email", var email, "--name", var name]
            || email.Length is < 3 or > 320 || !email.Contains('@', StringComparison.Ordinal) || name.Length is < 1 or > 100)
        {
            await output.WriteLineAsync("Usage: add-user --email a@example.com --name \"Ada\", then the password on standard input");
            return 2;
        }
        var password = await input.ReadLineAsync(cancellationToken) ?? "";
        if (password.Length is < Users.MinPassword or > Users.MaxPassword)
        {
            await output.WriteLineAsync($"Refused: the password must be {Users.MinPassword} to {Users.MaxPassword} characters.");
            return 1;
        }
        if (await services.GetRequiredService<Users>().CreateAsync(email, name, password, cancellationToken) is null)
        {
            await output.WriteLineAsync("Refused: that email already has an account.");
            return 1;
        }
        await output.WriteLineAsync($"Added {email}.");
        return 0;
    }
}
