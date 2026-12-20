extends SceneTree

const FALL_DAMAGE_MULTIPLIER := 6
const MULTIPLY := 2

# Run with --fixed-fps 60 locally, or in real time with -- host and -- client.
func _initialize() -> void:
	_run.call_deferred()


func _run() -> void:
	var floor_body := StaticBody3D.new()
	var collider := CollisionShape3D.new()
	collider.shape = WorldBoundaryShape3D.new()
	floor_body.add_child(collider)
	root.add_child(floor_body)
	var args := OS.get_cmdline_user_args()
	if not args.is_empty():
		await _check_peer(args[0] == "host")
		return

	var mob = preload("res://entity/animated_entity.tscn").instantiate()
	mob.ModelScene = preload("res://models/enemy models/skeletonidle.fbx")
	mob.position.y = 11
	mob.get_node("AttributesComponent").BaseDefense = 100
	root.add_child(mob)
	var player = preload("res://entity/Player/player.tscn").instantiate()
	player.name = "1"
	player.position = Vector3(5, 4, 0)
	root.add_child(player)
	for frame in 100:
		await physics_frame
	assert(player.is_on_floor() and player.Health.CurrentHealth == 100)
	assert(mob.is_on_floor() and absf(mob.Health.CurrentHealth - 75) < 2)
	var hp: float = mob.Health.CurrentHealth
	mob.Attributes.SetModifier("immune", FALL_DAMAGE_MULTIPLIER, MULTIPLY, 0.0)
	mob.position.y += 21
	player.position.y += 20
	for frame in 140:
		await physics_frame
	assert(mob.is_on_floor() and mob.Health.CurrentHealth == hp)
	assert(player.is_on_floor() and player.Health.CurrentHealth > 0 and player.Health.CurrentHealth < 6)
	player.Health.Heal(100)
	player.position.y += 21
	for frame in 140:
		await physics_frame
	assert(player.AwaitingRespawn and player.Health.CurrentHealth == 0)
	print("FallDamageTests: all checks passed")
	quit()


func _check_peer(host: bool) -> void:
	var peer := ENetMultiplayerPeer.new()
	var api := root.multiplayer
	if host:
		assert(peer.create_server(19874) == OK)
	else:
		assert(peer.create_client("127.0.0.1", 19874) == OK)
	api.multiplayer_peer = peer
	if host:
		print("HOST READY")
		await api.peer_connected
	else:
		await api.connected_to_server
	var player = preload("res://entity/Player/player.tscn").instantiate()
	player.name = str(api.get_peers()[0] if host else api.get_unique_id())
	player.position.y = 11
	if host:
		player.get_node("AttributesComponent").BaseFallDamageMultiplier = 0.35
	root.add_child(player)
	for frame in 180:
		await physics_frame
		if player.Health.CurrentHealth < 100:
			break
	assert(absf(player.Health.CurrentHealth - 87.5) < 2)
	print("FallDamageTests: peer passed ", player.Health.CurrentHealth)
	if host:
		await create_timer(0.5).timeout
	quit()
