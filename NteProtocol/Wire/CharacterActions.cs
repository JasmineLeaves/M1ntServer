namespace MintServer.NteProtocol.Wire;

public enum CharacterState : byte
{
    Invalid = 0, Falling = 1, Swimming = 2, Flying = 3, Exhausting = 4, HitStun = 5,
    Surmount = 6, Sprinting = 7, Dead = 8, Jumping = 9, Climbing = 10, BowAimming = 11,
    UseAbilities = 12, Crime = 13, CaseInteract = 14, SelfieNormalWalk = 15, TakingElevator = 16,
    Dialogue = 17, Sequence = 18, SwitchCharacter = 19, SelfieWalk = 20, Driving = 21,
    SelfieDrone = 22, Patrol = 23, LevelTransfer = 24, NPCShop = 25, WaitInput = 26,
    InRoom = 27, DrivingWaterVehicle = 28, InteractSmartObject = 29, InteractInfoMenu = 30,
    CommonOpenUI = 31, Gliding = 32, Leisure = 33, HandmadeShelf = 34, FPItemInteract = 35,
    ChangeCamera = 36, Diving = 37, Sneak = 38, Fishing = 39, BoardTrain = 40, DrumPlay = 41,
    BoardShip = 42, Sleep = 43, VisionSoulCollect = 44, RollerCoaster = 45, RideNPC = 46,
    ZeroGravityState = 47, Sit = 48, RoomPairBehavior = 49, HoldingHands = 50, MoveTo = 51,
    PrisonWaterGun = 52, MirrorFlip = 53, InFairyWheel = 54, ShopInteract = 55, HoldUmbrella = 56,
    VehicleCombat = 57, VehicleExpropriate = 58, Volleyball = 59, GlideLaunch = 60,
    GuitarPlay = 61, HotAirBalloon = 62, PukalandMiniGame = 63, TPSMode = 64, Swing = 65,
    StoryRailWalking = 66, ForceInTrainSound = 67, InCableCar = 68
}

public enum StateExecutionPolicy : byte { Local, Server, Client }

public sealed record CharacterStateRequest(CharacterState State, CharacterState Requester, float Time,
    StateExecutionPolicy Policy, CurrentPredictionKey PredictionKey, BitBuffer Body);

public readonly record struct AbilityActivationInfo(byte Mode, bool CanBeEndedByOtherInstance, CurrentPredictionKey PredictionKey);

public sealed record AbilityEventData(NetworkGuid SelectedActor, UnrealName Section, UnrealRotation Rotation,
    UnrealVector Direction, UnrealVector Location, UnrealRotation JoystickRotation, float PlayRate, double TriggerTime);

public readonly record struct AbilityBatch(uint Handle, CurrentPredictionKey Key, bool InputPressed, bool Ended);
public sealed record AbilityGameplayEvent(string Tag, NetworkGuid Instigator, NetworkGuid Target);
public readonly record struct SkillRootMotionArgs(byte NotifyType, byte TaskType, float TriggerBeginTime,
    UnrealName SectionName, UnrealVector Vector, NetworkGuid TargetActor, float JumpDistance);
public readonly record struct SkillEffectEndInfo(NetworkGuid OwnerCharacter, UnrealVector Location,
    UnrealRotation Rotation, UnrealVector Velocity);

/// <summary>Current-build RPC structs. Nested reflected fields have no RPC parameter presence bits.</summary>
public static class CharacterActionWire
{
    public static uint Handle(BitReader reader) => reader.Bit() ? reader.U32() : 0;
    public static CurrentPredictionKey Prediction(BitReader reader) => reader.Bit() ? CurrentPredictionKey.Read(reader) : default;

    public static AbilityBatch Batch(BitReader reader)
    {
        if (!reader.Bit()) throw new InvalidDataException("Missing ability batch.");
        var handle = reader.U32();
        var key = CurrentPredictionKey.Read(reader);
        ReadEmptyTargetData(reader);
        return new(handle, key, reader.Bit(), reader.Bit());
    }

    private static void ReadEmptyTargetData(BitReader reader)
    {
        reader.Read(8); // Native target-data handle UniqueId, then uint8 item count.
        if (reader.Read(8) != 0) throw new InvalidDataException("Nonempty target data needs its concrete struct decoder.");
    }

    public static BitBuffer EmptyGameplayEvent(BitReader reader)
    {
        var start = reader.Position;
        // A missing RPC struct parameter has no payload; a present one uses native nested serializers.
        if (!reader.Bit()) return new([], 0);
        _ = GameplayTag(reader);
        for (var i = 0; i < 4; i++) reader.Packed();
        if (reader.Bit()) throw new InvalidDataException("Nonempty gameplay effect context is not implemented.");
        if (!reader.Bit() || !reader.Bit()) throw new InvalidDataException("Nonempty gameplay tags require the tag dictionary.");
        if (!float.IsFinite(reader.F32())) throw new InvalidDataException("Invalid event magnitude.");
        ReadEmptyTargetData(reader);
        var end = reader.Position;
        reader.Position = start;
        return reader.Bits(end - start);
    }

    public static string GameplayTag(BitReader reader)
    {
        if (reader.Bit() || reader.Bit()) throw new InvalidDataException("Compressed gameplay tag dictionary is unavailable.");
        var name = reader.Name();
        if (name.Text == null && name.Index == 0) return "None";
        if (name.Text is not { } tag || tag.Length > 256) throw new InvalidDataException("Unsupported gameplay tag name.");
        return tag;
    }

    public static AbilityGameplayEvent GameplayEvent(BitReader reader)
    {
        if (!reader.Bit()) return new("None", default, default);
        var tag = GameplayTag(reader);
        var instigator = new NetworkGuid(reader.Packed());
        var target = new NetworkGuid(reader.Packed());
        reader.Packed(); reader.Packed(); // Optional objects are not trusted as effect definitions.
        if (reader.Bit()) throw new InvalidDataException("Gameplay effect context serializer is unavailable.");
        if (!reader.Bit() || !reader.Bit()) throw new InvalidDataException("Gameplay tag container dictionary is unavailable.");
        if (!float.IsFinite(reader.F32())) throw new InvalidDataException("Nonfinite gameplay event magnitude.");
        ReadEmptyTargetData(reader);
        return new(tag, instigator, target);
    }

    public static AbilityActivationInfo ActivationInfo(BitReader reader)
    {
        if (!reader.Bit()) return default;
        var mode = (byte)reader.Read(3);
        if (mode > 4) throw new InvalidDataException("Invalid ability activation mode.");
        return new(mode, reader.Bit(), CurrentPredictionKey.Read(reader));
    }

    public static CharacterStateRequest StateRequest(BitReader reader, bool enter)
    {
        if (!reader.Bit()) throw new InvalidDataException("Missing character state request.");
        var start = reader.Position;
        var state = (CharacterState)reader.Read(7);
        ReadArguments(reader);
        if (enter)
        {
            ReadParameterWrappers(reader);
        }
        var requester = enter ? CharacterState.Invalid : (CharacterState)reader.Read(7);
        var time = reader.F32();
        var policy = (StateExecutionPolicy)reader.Read(2);
        var prediction = CurrentPredictionKey.Read(reader);
        if (!float.IsFinite(time) || time < 0 || policy > StateExecutionPolicy.Client)
            throw new InvalidDataException("Invalid character state timestamp or execution policy.");
        var end = reader.Position;
        reader.Position = start;
        var body = reader.Bits(end - start);
        return new(state, requester, time, policy, prediction, body);
    }

    private static void ReadArguments(BitReader reader)
    {
        // FVarList::NetSerialize (0x1489a02f0): uint32 count followed by tagged values.
        var count = reader.U32();
        if (count > 2048) throw new InvalidDataException("Too many state arguments.");
        for (var i = 0U; i < count; i++)
        {
            var type = reader.Read(8);
            switch (type)
            {
                case 0: break;
                case 1:
                    if (reader.U32() > 1) throw new InvalidDataException("Invalid state argument bool.");
                    break;
                case 2: case 6: reader.Read(8); break;
                case 3: case 7: reader.Read(16); break;
                case 4: case 8: reader.Read(32); break;
                case 5: case 9: reader.Read(64); break;
                case 10:
                    if (!float.IsFinite(reader.F32())) throw new InvalidDataException("Invalid state argument float.");
                    break;
                case 11:
                    if (!double.IsFinite(reader.F64())) throw new InvalidDataException("Invalid state argument double.");
                    break;
                case 12: case 13:
                    // Preserve the original string bytes when projecting the request back to the client.
                    var size = unchecked((int)reader.U32());
                    if (size == int.MinValue || Math.Abs((long)size) > 4096)
                        throw new InvalidDataException("State argument string is too large.");
                    var bytes = reader.Bytes(checked(Math.Abs(size) * (size < 0 ? 2 : 1)));
                    if (bytes.Length > 0 && (bytes[^1] != 0 || size < 0 && bytes[^2] != 0))
                        throw new InvalidDataException("Unterminated state argument string.");
                    break;
                case 14: reader.Packed(); break;
                case 16: case 17:
                    RequireFinite(reader.Vector());
                    break;
                default:
                    throw new InvalidDataException($"Unsupported state argument type: {type}.");
            }
        }
    }

    private static int ReadParameterWrappers(BitReader reader)
    {
        // FParameterWrapperArray::NetSerialize (1.5.14 RVA 0x6bdc980 / 1.5.6 RVA 0x6bdc7c0):
        // uint32 count (max 0x400), followed by count FParameterWrapper::NetSerialize items (0x6bdc2f0).
        // ReadParameterIndex is not serialized on the wire.
        var count = reader.U32();
        if (count > 1024) throw new InvalidDataException("Too many state parameter wrappers.");
        for (var i = 0U; i < count; i++)
        {
            var type = (byte)reader.Read(8);
            if (type is 36 or 37 or 38)
                reader.Name();
            if (type == 35)
            {
                reader.Packed();
            }
            else if (type == 37)
            {
                var objectCount = unchecked((int)reader.U32());
                if (objectCount is < 0 or > 1024)
                    throw new InvalidDataException("Invalid state parameter object array count.");
                for (var j = 0; j < objectCount; j++) reader.Packed();
            }
            else
            {
                var byteCount = unchecked((int)reader.U32());
                if (byteCount is < 0 or > 65536)
                    throw new InvalidDataException("Invalid state parameter binary payload length.");
                if (byteCount > 0) reader.Bytes(byteCount);
            }
        }
        return checked((int)count);
    }

    public static int ParameterWrapperArrayParam(BitReader reader) =>
        reader.Bit() ? ReadParameterWrappers(reader) : 0;

    public static SkillRootMotionArgs RootMotionArgs(BitReader reader)
    {
        if (!reader.Bit()) return default;
        // FSkillRootMotionForRepParam::NetSerialize (1.5.14 RVA 0x793d380):
        // uint8 NotifyType, uint8 RootMotionTaskType, float TriggerBeginTime,
        // optional FName GATriggerSectionName when NotifyType == 3,
        // then task-specific payload: 0/1 -> FVector, 2 -> PackedGuid, 3 -> float JumpDistance.
        var notifyType = (byte)reader.Read(8);
        var taskType = (byte)reader.Read(8);
        var triggerBeginTime = reader.F32();
        if (!float.IsFinite(triggerBeginTime))
            throw new InvalidDataException("Invalid root motion trigger time.");
        var section = notifyType == 3 ? reader.Name() : default;
        if (section.Text?.Length > 128) throw new InvalidDataException("Invalid root motion section name.");
        UnrealVector vector = default;
        NetworkGuid targetActor = default;
        var jumpDistance = 0F;
        switch (taskType)
        {
            case 0:
            case 1:
                vector = reader.Vector();
                RequireFinite(vector);
                break;
            case 2:
                targetActor = new(reader.Packed());
                break;
            case 3:
                jumpDistance = reader.F32();
                if (!float.IsFinite(jumpDistance)) throw new InvalidDataException("Invalid root motion jump distance.");
                break;
        }
        return new(notifyType, taskType, triggerBeginTime, section, vector, targetActor, jumpDistance);
    }

    public static void TargetDataParam(BitReader reader)
    {
        if (!reader.Bit()) return;
        ReadEmptyTargetData(reader);
    }

    public static void GuidParam(BitReader reader)
    {
        if (!reader.Bit()) return;
        for (var i = 0; i < 4; i++) reader.U32();
    }

    public static SkillEffectEndInfo SkillEffectEndParam(BitReader reader)
    {
        if (!reader.Bit()) return default;
        var owner = new NetworkGuid(reader.Packed());
        var location = reader.Vector();
        RequireFinite(location);
        var rotation = reader.Rotation();
        var velocity = reader.Vector();
        RequireFinite(velocity);
        return new(owner, location, rotation, velocity);
    }

    public static void BufferDataParam(BitReader reader)
    {
        if (!reader.Bit()) return;
        var buffName = reader.Name();
        if (buffName.Text?.Length > 256) throw new InvalidDataException("Invalid buffer name.");
        if (!reader.Bit()) throw new InvalidDataException("Nonempty BufferData DynamicGrantedTags require the tag dictionary.");
        _ = reader.U32(); // nLevel
        var duration = reader.F32();
        var modifyDuration = reader.F32();
        var period = reader.F32();
        _ = reader.U32(); // nStackCount
        var strengthMult = reader.F32();
        var strengthAdd = reader.F32();
        _ = reader.Read(64); // nStartTime
        _ = reader.Bit(); // CalcOfflineTime
        if (!float.IsFinite(duration) || !float.IsFinite(modifyDuration) || !float.IsFinite(period)
            || !float.IsFinite(strengthMult) || !float.IsFinite(strengthAdd))
            throw new InvalidDataException("Nonfinite BufferData float.");
    }

    public static NetworkGuid ObjectParam(BitReader reader) => reader.Bit() ? new(reader.Packed()) : default;
    public static UnrealName NameParam(BitReader reader)
    {
        if (!reader.Bit()) return default;
        var name = reader.Name();
        if (name.Text?.Length > 256) throw new InvalidDataException("Unsupported RPC name parameter.");
        return name;
    }
    public static float FloatParam(BitReader reader)
    {
        var value = reader.Bit() ? reader.F32() : 0F;
        if (!float.IsFinite(value)) throw new InvalidDataException("Nonfinite RPC float parameter.");
        return value;
    }
    public static int Int32Param(BitReader reader) => reader.Bit() ? unchecked((int)reader.U32()) : 0;
    public static uint UInt32Param(BitReader reader) => reader.Bit() ? reader.U32() : 0U;
    public static uint EnumParam(BitReader reader, int bits, uint maxExclusive)
    {
        var value = reader.Bit() ? (uint)reader.Read(bits) : 0U;
        if (value >= maxExclusive) throw new InvalidDataException($"RPC enum value {value} out of range.");
        return value;
    }

    public static AbilityEventData EventData(BitReader reader)
    {
        if (!reader.Bit()) return new(default, new(0, null), default, default, default, default, 1F, 0);
        var actor = new NetworkGuid(reader.Packed());
        var section = reader.Name();
        var rotation = reader.Rotation();
        var direction = reader.Vector();
        var location = reader.Vector();
        var joystick = reader.Rotation();
        var rate = reader.F32();
        var time = reader.F64();
        RequireFinite(direction);
        RequireFinite(location);
        if (section.Text?.Length > 128 || !float.IsFinite(rate) || !double.IsFinite(time) || time < 0)
            throw new InvalidDataException("Invalid ability event data.");
        // Native HTAbilitySystemComponent (0x14790ee40) clamps out-of-range play rates (including 0) to 1.0.
        if (rate < 0.42F || rate > 1.3F) rate = 1F;
        return new(actor, section, rotation, direction, location, joystick, rate, time);
    }

    public static void End(BitReader reader)
    {
        if (reader.Remaining != 0) throw new InvalidDataException("Trailing character action data.");
    }

    private static void RequireFinite(UnrealVector value)
    {
        if (!double.IsFinite(value.X) || !double.IsFinite(value.Y) || !double.IsFinite(value.Z))
            throw new InvalidDataException("Nonfinite character action vector.");
    }
}
