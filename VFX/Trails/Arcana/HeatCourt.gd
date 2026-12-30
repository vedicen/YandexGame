extends Node3D

const STONE := Color("39496b")
const TRIM := Color("92845d")
const GLOW := Color("47c6ed")
var material := ShaderMaterial.new()


func _ready() -> void:
	material.shader = preload("Court.gdshader")
	_box(Vector3(0,0,-3.0), Vector3(14,9,0.04), Color.WHITE, 1)
	for i in range(-5, 6):
		var x := i*0.88
		var z := -0.46
		_box(Vector3(x,0,z), Vector3(0.205,3.8,0.19), STONE)
		for sign_x in [-1.0, 1.0]:
			_box(Vector3(x+sign_x*0.081,0,z+0.1), Vector3(0.012,3.8,0.016), TRIM)
		_box(Vector3(x,0,z+0.1), Vector3(0.026,3.8,0.014), Color("10192f"))
		_box(Vector3(x,0,z+0.113), Vector3(0.008,3.8,0.01), GLOW, 2)
		for y in [-1.03,1.06]:
			_box(Vector3(x,y,z), Vector3(0.33,0.135,0.29), STONE)
			for border in [-0.059,0.059]:
				_box(Vector3(x,y+border,z), Vector3(0.35,0.018,0.31), TRIM)
			var gem := _box(Vector3(x,y,z+0.16),Vector3(0.067,0.067,0.02),GLOW,2)
			gem.rotation.z = PI/4.0
		for sign_x in [-1.0,1.0]:
			var brace := _box(Vector3(x+sign_x*0.23,1.34,z),Vector3(0.12,0.65,0.17),STONE)
			brace.rotation.z = -sign_x*0.71
	_box(Vector3(0,2.01,-0.36), Vector3(9,0.36,0.3), STONE.darkened(0.45))
	for y in [-1.21,-0.83,1.63,1.85]:
		_box(Vector3(0,y,-0.68),Vector3(9,0.11,0.22),STONE)
		_box(Vector3(0,y+0.05,-0.55),Vector3(9,0.014,0.025),TRIM)
	for i in 12:
		_box(Vector3(0,-1.34-i*0.13,-0.51+i*0.08),Vector3(9,0.131,0.2),STONE.darkened(i*0.06))


func _box(center: Vector3, size: Vector3, tint: Color, kind := 0) -> MeshInstance3D:
	var mesh := BoxMesh.new()
	mesh.size = size
	var part := MeshInstance3D.new()
	part.mesh = mesh
	part.position = center
	part.material_override = material
	add_child(part)
	part.set_instance_shader_parameter("stone",tint)
	part.set_instance_shader_parameter("kind",kind)
	return part
