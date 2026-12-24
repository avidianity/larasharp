using Larasharp.Framework.Configuration;

namespace Larasharp.Framework.OAuth.Commands;

/// <summary>Changes the signing keys in the environment file of the application.</summary>
internal sealed class SigningKeyFile(string root)
{
    private readonly string path = Path.Combine(root, ".env");

    internal bool Exists => File.Exists(path);

    /// <summary>Applies one step. A step that throws leaves the file as it was.</summary>
    internal void Change(Func<SigningKeyValues, SigningKeyValues> step)
    {
        FileProtection.Check(path);
        var content = File.ReadAllText(path);
        var current = SigningKeyValues.Read(name => EnvironmentText.Read(content, name));
        var changed = step(current).ChangesFrom(current)
            .Aggregate(content, (text, change) => EnvironmentText.Upsert(text, change.Name, change.Value));
        if (changed != content)
            FileProtection.WriteOwnerOnly(path, changed, overwrite: true);
    }

    /// <summary>Writes a first key.</summary>
    /// <returns>False when a key exists.</returns>
    internal bool Create()
    {
        var isMissing = false;
        Change(keys =>
        {
            isMissing = keys.Active is null;
            return isMissing ? keys.Create() : keys;
        });
        return isMissing;
    }
}
