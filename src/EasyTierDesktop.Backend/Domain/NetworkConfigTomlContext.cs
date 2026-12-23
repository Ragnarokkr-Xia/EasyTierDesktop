using Tomlyn.Model;
using Tomlyn.Serialization;

namespace EasyTierDesktop.Backend.Domain;

[TomlSerializable(typeof(TomlTable))]
internal partial class NetworkConfigTomlContext : TomlSerializerContext;
