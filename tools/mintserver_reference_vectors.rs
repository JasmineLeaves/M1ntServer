// Appended only to a temporary source copy by generate_mintserver_vectors.py.
#[cfg(test)]
mod differential {
    use super::*;
    use std::any::TypeId;
    use bitstream_io::BitWrite;
    use fadia_engine::{replication::RepLayout, util::OutBitWriter};
    use crate::logic::{layout::*, mode::HTGameMode, rpc::RpcContext, replication::InRPC};

    fn layout_name(layout: &dyn logic::ObjectLayout) -> &'static str {
        let id = layout.type_id();
        macro_rules! name {
            ($($ty:ty),*) => { $(if id == TypeId::of::<$ty>() { return stringify!($ty); })* };
        }
        name!(PlayerControllerBase, PlayerState, HTPlayerCharacter, HTAttributeSet,
            AbilitySystemComponent, StateManagerComponent, WeaponBase, WorldDataLayers,
            InventoryComponent);
        if id == TypeId::of::<logic::state::HTGameState>() { return "HTGameState"; }
        if id == TypeId::of::<logic::state::GameExperienceComponent>() { return "GameExperienceComponent"; }
        "NullLayout"
    }

    fn capture(world: &net::World) -> serde_json::Value {
        let mut rows = Vec::new();
        for (guid, object) in &world.objects {
            let name = layout_name(object.rep_layout.as_ref());
            if name == "NullLayout" { continue; }
            let mut data = Vec::new();
            let mut out = OutBitWriter::new(&mut data);
            object.rep_layout.serialize_layout_properties(&mut out, true).unwrap();
            out.write_bit(true).unwrap(); out.byte_align().unwrap();
            let custom: Vec<_> = object.rep_layout.serialize_custom_properties(true).unwrap()
                .iter().map(|(index, data)| serde_json::json!([index, hex::encode(data)])).collect();
            let rpcs: Vec<_> = object.queued_rpcs.iter().filter(|(index, _)| *index != 486)
                .map(|(index, data)| serde_json::json!([index, hex::encode(data)])).collect();
            let hotta = object.queued_rpcs.iter().find(|(index, _)| *index == 486).map(|(_, data)| {
                use crate::logic::rpc::RpcArgument;
                use bitstream_io::BitRead;
                let mut reader = fadia_engine::util::InBitReader::new(std::io::Cursor::new(data.as_ref()));
                assert!(reader.read_bit().unwrap());
                let container = logic::hotta::HottaReplicatedObjectPropertyContainer::deserialize(&mut reader).unwrap();
                let properties: serde_json::Map<String, serde_json::Value> = container.properties.iter().map(|property| {
                    let fadia_engine::util::FName::Custom(name) = &property.name else { panic!("unexpected hardcoded property name") };
                    (name.clone(), serde_json::json!(hex::encode(&property.datas)))
                }).collect();
                serde_json::json!({"owner": container.owner.0, "properties": properties})
            });
            rows.push(serde_json::json!({"guid": guid.0, "name": name, "layout": hex::encode(data), "custom": custom, "rpcs": rpcs, "hotta": hotta}));
        }
        rows.sort_by_key(|row| row["guid"].as_u64().unwrap());
        serde_json::json!(rows)
    }

    #[test]
    fn export_vectors() {
        std::env::set_current_dir(std::env::var("MINTSERVER_REFERENCE").unwrap()).unwrap();
        let assets = Box::leak(Box::new(GameAssets::load().unwrap()));
        let globals = Box::leak(Box::new(config::GameplayGlobals {
            map: "/Game/Maps/Map_bigworld/XL_map_bigworld_test".into(),
            game_name: "/Game/Blueprints/GameMode/BP_HTGameMode.BP_HTGameMode_C".into(),
            redirect_url: " -HybridMode=1".into(), player_character: "Player_039_Fadia".into(),
        }));
        let mut world = net::World::new::<HTGameMode>(assets, globals);
        for object in world.objects.values_mut() {
            if object.rep_layout.as_ref().type_id() == TypeId::of::<logic::state::HTGameState>() {
                let state = object.layout_mut::<logic::state::HTGameState>();
                state.hotta_server_date_time_now.set_value(123456789);
                state.hotta_server_date_time_utc_now.set_value(112656789);
            }
        }
        let id = net::SessionID { session_id: 1, client_id: 2, remote_addr: "127.0.0.1:12345".parse().unwrap() };
        let mut connection = net::NetConnection::new(id, logic::actor::NetPlayerIndex(0), (100, 200), net::differential_sender(id));
        world.notify_control_message(&mut connection, net::ControlChannelMessage::Login(net::Login(
            "response".into(), "/Game/test".into(), 0, "9_1337".into(), "Windows".into()))).unwrap();
        world.notify_control_message(&mut connection, net::ControlChannelMessage::Join(net::Join())).unwrap();
        // The stage machine drains possession before dispatching the bootstrap;
        // the differential harness feeds the 208 uplink directly instead.
        connection.pending_join = false;
        // Normalize project branding while leaving the third-party source copy unchanged.
        for object in world.objects.values_mut() {
            if object.rep_layout.as_ref().type_id() == TypeId::of::<PlayerState>() {
                let state = object.layout_mut::<PlayerState>();
                state.player_name_private.set_value("EbonCore".into());
                state.str_role_name.set_value("EbonCore".into());
            }
        }
        let spawn = capture(&world);
        let controller = *world.player_controller_map.get(&logic::actor::NetPlayerIndex(0)).unwrap();
        let archetype = world.actors.get(&controller).unwrap().archetype_guid;
        let handler = world.objects.get(&archetype).unwrap().rep_layout.get_handler_func(208).unwrap();
        handler(RpcContext { actor_guid: controller, self_guid: archetype, world: &mut world, connection: &mut connection },
            InRPC { rep_index: 197, data: Box::from([]) }).unwrap();
        let initialized = capture(&world);
        let mut primitive = Vec::new();
        let mut out = OutBitWriter::new(&mut primitive);
        use fadia_engine::util::{PackedBitWriteExt, FStringWriteExt, quantized::QuantizedWriteExt};
        out.write(3, 5u8).unwrap();
        for value in [0u32, 1, 127, 128, 16383, 16384, u32::MAX] { out.write_packed_int(value).unwrap(); }
        out.write_string("EbonCore 测试").unwrap();
        out.write_packed_vector(&fadia_engine::vector::FVector3d::new(-79551.5, 158422.4, 4939.1), 10).unwrap();
        out.write_bit(true).unwrap(); out.byte_align().unwrap();
        let output = serde_json::json!({"primitive": hex::encode(primitive), "spawn": spawn, "initialized": initialized});
        std::fs::write(std::env::var("MINTSERVER_VECTOR_OUTPUT").unwrap(), serde_json::to_vec_pretty(&output).unwrap()).unwrap();
    }
}
