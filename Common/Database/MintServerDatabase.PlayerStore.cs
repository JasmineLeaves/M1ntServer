using System.Data;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;

namespace MintServer.Database;

public sealed partial class MintServerDatabase
{
    public PlayerData? LoadPlayer(long accountId)
    {
        lock (_gate)
        {
            return Transaction(() =>
            {
                PlayerData data;
                using (var command = Command("SELECT revision,payload_version,data_json FROM players WHERE account_id=$id", ("$id", accountId)))
                using (var reader = command.ExecuteReader())
                {
                    if (!reader.Read()) return null;
                    if (reader.GetInt32(1) != 1) throw new InvalidDataException("Unsupported player payload version.");
                    data = Deserialize<PlayerData>(reader.GetString(2));
                    data.AccountId = accountId;
                    data.Revision = reader.GetInt64(0);
                }
                data.Characters = ReadRows<CharacterData>("characters", "slot", accountId);
                data.Weapons = ReadRows<WeaponData>("weapons", "instance_id", accountId);
                data.Inventory = ReadRows<InventoryItemData>("inventory", "instance_id", accountId);
                using var features = Command("SELECT feature_key,data_json FROM player_features WHERE account_id=$id ORDER BY feature_key", ("$id", accountId));
                using var rows = features.ExecuteReader();
                while (rows.Read()) data.Features.Add(rows.GetString(0), Deserialize<JsonElement>(rows.GetString(1)));
                ValidatePlayer(data);
                return data;
            });
        }
    }

    public long SavePlayer(PlayerData snapshot) => Measure(PlayerSaveDuration, () =>
    {
        ValidatePlayer(snapshot);
        // Serialization detaches all mutable collections before opening the write transaction.
        var header = JsonNode.Parse(Serialize(snapshot))?.AsObject()
            ?? throw new InvalidDataException("Cannot serialize player state.");
        foreach (var key in new[] { "characters", "weapons", "inventory", "features" }) header.Remove(key);
        var headerJson = header.ToJsonString();
        var characters = snapshot.Characters.Select(row => (row.Key, row.Slot, Json: Serialize(row))).ToArray();
        var weapons = snapshot.Weapons.Select(row => (row.InstanceId, row.TemplateId, Json: Serialize(row))).ToArray();
        var inventory = snapshot.Inventory.Select(row => (row.InstanceId, row.Container, row.TemplateId, row.Quantity, Json: Serialize(row))).ToArray();
        var features = snapshot.Features.Select(row => (row.Key, Json: Serialize(row.Value))).ToArray();
        lock (_gate)
        {
            return Transaction(() =>
            {
                var stored = Scalar("SELECT revision FROM players WHERE account_id=$id", ("$id", snapshot.AccountId));
                if ((stored == null && snapshot.Revision != 0) || (stored != null && Convert.ToInt64(stored) != snapshot.Revision))
                    throw new DBConcurrencyException("Player revision changed; refusing to overwrite a newer save.");
                var next = checked(snapshot.Revision + 1);
                Execute("INSERT INTO players VALUES($id,$revision,1,$json,$now) ON CONFLICT(account_id) DO UPDATE SET revision=excluded.revision,data_json=excluded.data_json,updated_utc=excluded.updated_utc",
                    ("$id", snapshot.AccountId), ("$revision", next), ("$json", headerJson), ("$now", Now()));
                foreach (var table in new[] { "characters", "weapons", "inventory", "player_features" })
                    Execute($"DELETE FROM {table} WHERE account_id=$id", ("$id", snapshot.AccountId));
                foreach (var row in characters)
                    Execute("INSERT INTO characters VALUES($id,$key,$slot,$json)", ("$id", snapshot.AccountId), ("$key", row.Key), ("$slot", row.Slot), ("$json", row.Json));
                foreach (var row in weapons)
                    Execute("INSERT INTO weapons VALUES($id,$instance,$template,$json)", ("$id", snapshot.AccountId), ("$instance", row.InstanceId), ("$template", row.TemplateId), ("$json", row.Json));
                foreach (var row in inventory)
                    Execute("INSERT INTO inventory VALUES($id,$instance,$container,$template,$quantity,$json)", ("$id", snapshot.AccountId), ("$instance", row.InstanceId), ("$container", row.Container), ("$template", row.TemplateId), ("$quantity", row.Quantity), ("$json", row.Json));
                foreach (var row in features)
                    Execute("INSERT INTO player_features VALUES($id,$key,$json)", ("$id", snapshot.AccountId), ("$key", row.Key), ("$json", row.Json));
                return next;
            });
        }
    });


    public Task<long> QueuePositionCheckpointAsync(PlayerPositionCheckpoint checkpoint)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (checkpoint.AccountId <= 0 || checkpoint.ExpectedRevision <= 0
            || !double.IsFinite(checkpoint.X) || !double.IsFinite(checkpoint.Y) || !double.IsFinite(checkpoint.Z))
            throw new ArgumentOutOfRangeException(nameof(checkpoint));
        var completion = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_checkpointQueue.Writer.TryWrite(new(checkpoint, completion)))
            completion.SetException(new InvalidOperationException("The position checkpoint queue is full or closed."));
        return completion.Task;
    }

    private async Task ProcessCheckpointsAsync()
    {
        await foreach (var write in _checkpointQueue.Reader.ReadAllAsync())
        {
            try { write.Completion.TrySetResult(SavePositionCheckpoint(write.Checkpoint)); }
            catch (Exception exception) { write.Completion.TrySetException(exception); }
        }
    }

    private long SavePositionCheckpoint(PlayerPositionCheckpoint checkpoint)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return Transaction(() =>
            {
                var next = checked(checkpoint.ExpectedRevision + 1);
                var changed = Execute("UPDATE players SET data_json=json_set(data_json,'$.position',json($position),'$.positionMap',$map,'$.positionScene',$scene), revision=$next, updated_utc=$now WHERE account_id=$id AND revision=$expected",
                    ("$position", JsonSerializer.Serialize(new[] { checkpoint.X, checkpoint.Y, checkpoint.Z }, JsonOptions)),
                    ("$map", checkpoint.Map), ("$scene", checkpoint.Scene), ("$next", next),
                    ("$now", Now()), ("$id", checkpoint.AccountId), ("$expected", checkpoint.ExpectedRevision));
                if (changed != 1) throw new DBConcurrencyException("Player revision changed; refusing to overwrite a newer save.");
                return next;
            });
        }
    }
    public static PlayerData Copy(PlayerData data) => PlayerDataJson.Copy(data);

}
