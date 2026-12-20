using MintServer.Configuration;
using MintServer.NteProtocol;

namespace MintServer.GameServer.Game.MintServer.State;

public static partial class MintServerLayouts
{
    public static ReplicatedLayout Create(string name, MintServerProtocolProfile profile, string? actualClass = null)
    {
        if (profile.UsesReferenceLayouts || name == "NullLayout") return CreateReference(name);
        var key = profile.ResolveLayoutKey(name, actualClass);
        // FastArray elements are written by WriteLayout as scoped property handles.
        // They have no actor channel, class net cache or RPC maximum of their own.
        var item = name == "GameplayAbilitySpec" && actualClass == null;
        if (!profile.TryLayoutBound(key, out var maximumIndex) && !item)
            throw new InvalidDataException($"Profile {profile.Id}: complete wire layout and RPC encoding for {key} are not confirmed.");
        var reference = name == "HTAttributeSet" && profile.ClientVersion == "1.6.5"
            ? Create165AttributeSetReference()
            : CreateReference(name);
        var fields = reference.Fields.Select(field =>
        {
            if (!profile.TryField(key, field.Name, out var binding))
                throw new InvalidDataException($"Profile {profile.Id}: no confirmed field binding for {key}.{field.Name}.");
            if (item && (binding.Handle == 0 || binding.Index != 0 || binding.Kind == null))
                throw new InvalidDataException($"Invalid nested ability field {key}.{field.Name} for {profile.Id}.");
            if (field.Index != 0 && binding.Index == 0)
                throw new InvalidDataException($"Profile {profile.Id}: custom field index for {key}.{field.Name} is not confirmed.");
            return new ReplicatedField(field.Name, binding.Kind ?? field.Kind, binding.Handle, binding.Index);
        }).ToList();
        if (name == "PlayerState" && profile.ClientVersion == "1.6.5")
        {
            foreach (var (fieldName, kind) in new[]
            {
                ("score", "PropertyF32"),
                ("create_role_utc_time", "PropertyI64"),
                ("current_spirit_resource", "PropertyI32"),
                ("strength_max", "PropertyF32"),
                ("dodge_consume_coe", "PropertyF32"),
                ("glide_consume_coe", "PropertyF32"),
                ("swiming_consume_coe", "PropertyF32"),
                ("vines_consume_coe", "PropertyF32"),
                ("camp_plan_names", "PropertyArray<CampPlanNameData>"),
                ("gait", "PropertyGait"),
                ("desired_gait", "PropertyGait"),
            })
            {
                if (!profile.TryField(key, fieldName, out var binding) || binding.Kind != kind
                    || binding.Handle == 0 || binding.Index != 0)
                {
                    throw new InvalidDataException($"Profile {profile.Id}: no exact PlayerState RepLayout binding for {fieldName}.");
                }
                fields.Add(new(fieldName, binding.Kind, binding.Handle, binding.Index));
            }
        }
        if (name == "AbilitySystemComponent"
            && profile.TryField(key, "spawned_attributes", out var spawnedBinding)
            && spawnedBinding.Kind != null && spawnedBinding.Handle != 0 && spawnedBinding.Index == 0)
        {
            fields.Add(new("spawned_attributes", spawnedBinding.Kind, spawnedBinding.Handle, spawnedBinding.Index));
        }
        if (name == "HTPlayerCharacter")
        {
            foreach (var fieldName in new[] { "item_net_id_solt", "item_net_id_serial" })
            {
                if (!profile.TryField(key, fieldName, out var binding) || binding.Kind == null
                    || binding.Handle == 0 || binding.Index != 0)
                {
                    throw new InvalidDataException($"Profile {profile.Id}: no confirmed item identity field for {key}.{fieldName}.");
                }
                fields.Add(new(fieldName, binding.Kind, binding.Handle, binding.Index));
            }
            if (profile.TryField(key, "weapon_hold_state", out var holdBinding)
                && holdBinding.Kind != null && holdBinding.Handle != 0 && holdBinding.Index == 0)
            {
                fields.Add(new("weapon_hold_state", holdBinding.Kind, holdBinding.Handle, holdBinding.Index));
            }
            if (profile.TryField(key, "current_interact_vehicle", out var vehicleBinding)
                && vehicleBinding.Kind == "PropertyObject" && vehicleBinding.Handle != 0 && vehicleBinding.Index == 0)
            {
                fields.Add(new("current_interact_vehicle", vehicleBinding.Kind, vehicleBinding.Handle, vehicleBinding.Index));
            }
            foreach (var fieldName in new[]
                     {
                         "tps_vehicle_lean_requested", "tps_ability_facing", "tps_hip_fire_facing"
                     })
            {
                if (profile.TryField(key, fieldName, out var tpsBinding)
                    && tpsBinding.Kind == "PropertyBool"
                    && tpsBinding.Handle != 0 && tpsBinding.Index == 0)
                {
                    fields.Add(new(fieldName, tpsBinding.Kind, tpsBinding.Handle, tpsBinding.Index));
                }
            }
        }
        if (name is "HTPlayerCharacter" or "WeaponBase")
        {
            var required = name == "HTPlayerCharacter" ? new[] { "hidden", "is_controlled_character" } : ["hidden"];
            foreach (var fieldName in required)
            {
                if (!profile.TryField(key, fieldName, out var binding) || binding.Kind != "PropertyBool"
                    || binding.Handle == 0 || binding.Index != 0)
                    throw new InvalidDataException($"Profile {profile.Id}: no confirmed visibility/control field for {key}.{fieldName}.");
                fields.Add(new(fieldName, binding.Kind, binding.Handle, binding.Index));
            }
        }
        return new(name, maximumIndex, fields.OrderBy(field => field.Handle).ToArray());
    }

    public static uint ObservedHandle(string layout, string field, MintServerProtocolProfile profile) =>
        profile.TryHandle(layout, field, out var handle) ? handle :
            throw new InvalidDataException($"Profile {profile.Id}: no confirmed replication handle for {layout}.{field}.");
}
