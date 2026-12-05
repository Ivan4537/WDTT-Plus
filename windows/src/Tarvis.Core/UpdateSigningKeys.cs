using System.Collections.ObjectModel;

namespace Tarvis.Core;

// Public release verification key. Private key is kept outside this repository.
public static class UpdateSigningKeys
{
    public static IReadOnlyDictionary<string, string> PublicKeys { get; } =
        new ReadOnlyDictionary<string, string>(new Dictionary<string, string>
        {
            ["p256-7f7a53f0c970fe4732b3804b"] = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAExtn+0P05hAN40QGe3RMdieDjTwUIqRlOl5DOjci5/rr55CsJ8hI1TeV8CsxnX5NxpmY5E5E7HJ1nMvBkhb/Oog=="
        });
}
