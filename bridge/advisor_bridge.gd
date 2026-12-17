# advisor_bridge.gd - Buckshot Roulette advisor bridge (Godot 4.1 autoload).
#
# Loaded by the game through override.cfg ([autoload] AdvisorBridge="*<path to this file>").
# It never edits the game's scripts or nodes: it only watches them and sends what the player can
# see on screen to the advisor at 127.0.0.1:47615, one JSON object per line.
#
# Public info only:
#   - shell counts as the game shows them at load, and each shell's colour as it leaves the gun
#     (a shot's result is read from the health counter, a beer's from the ejected shell)
#   - the player's OWN magnifier and burner phone results, read from what is drawn on screen
#   - HP, items on the table, handcuffs, sawed-off barrel, whose turn it is
# It never sends the hidden shell order or what the dealer learns with his own items, with one
# exception the player has to ask for: cheat mode. Only after the advisor sends
# {"type":"cheat","on":true} does the bridge send the real shell order ({"type":"shells",...}, see
# _watch_cheat). Every new connection starts with cheat mode off.
#
# Singleplayer only. Multiplayer uses different scripts (and up to 4 players); there the bridge
# says hello with mode "unsupported" and stays quiet.
#
# It also says where the player is in the intro and the match ({"type":"phase","phase":"Door"},
# {"type":"phase","phase":"RoundWon","round":1}, see _watch_phase), so the advisor can keep them
# company from the menu to the cash.
#
# It also sends the game's volume ({"type":"volume","level":0.8}, see _watch_volume), so the
# overlay's few sounds are as loud as the game is, muted with it, with no slider of their own.
#
# It draws nothing in the game. The only thing it reads back is the cheat switch above. The advice
# shows in the advisor's own overlay window.
#
# Safety: GDScript has no try/catch, so every lookup goes through get() and is_instance_valid(),
# nothing here calls game functions that change state, and sending never blocks the game.
extends Node

const HOST := "127.0.0.1"
const PORT := 47615
const RETRY_SECONDS := 2.0
const PROTOCOL_VERSION := 5     # 4: the cheat switch (reads {"type":"cheat"} back, sends "shells"); 5: "volume"
const MAX_INBOX := 4096          # bytes; the advisor only ever sends short cheat lines
const MAX_REPLAY := 500          # messages kept since the last load, re-sent after a reconnect
const MAX_OUTBOX := 256 * 1024   # bytes; if the advisor stops reading, drop the connection

# Game item names -> the advisor's item names.
const ITEM_NAMES := {
	"magnifying glass": "MagnifyingGlass", "cigarettes": "Cigarettes", "beer": "Beer",
	"handsaw": "Handsaw", "handcuffs": "Handcuffs", "burner phone": "BurnerPhone",
	"inverter": "Inverter", "adrenaline": "Adrenaline", "expired medicine": "ExpiredMedicine",
}

# Shotgun animations (ShotgunShooting.gd / DealerIntelligence.gd) -> [shooter, target].
const SHOT_ANIMATIONS := {
	"player shoot self": ["Player", "Player"], "player shoot dealer": ["Player", "Dealer"],
	"enemy shoot self": ["Dealer", "Dealer"], "enemy shoot player": ["Dealer", "Player"],
}

# ---- connection ----
var _peer := StreamPeerTCP.new()
var _retry_in := 0.0
var _was_connected := false
var _outbox := PackedByteArray()        # bytes waiting to be sent, flushed a bit every frame
var _since_load: Array[String] = []     # replayed on reconnect so the advisor catches up
var _inbox := ""                        # what the advisor sent, up to the next newline

# ---- the game's volume (see _watch_volume) ----
const VOLUME_SECONDS := 0.25  # how often to look
const VOLUME_RESEND := 10.0   # and how often to say it again anyway, in case a line got lost
var _volume_in := 0.0
var _volume_sent := -1.0      # the level last sent; -1: send it again (a new connection)
var _volume_resend_in := 0.0

# ---- cheat mode (asked for by the advisor; off on every new connection) ----
var _cheat := false
var _cheat_order = null       # the shell order last sent, so it is only sent when it changes

# ---- game nodes (found at runtime by script path) ----
var _rm: Node            # RoundManager: HP, cuffs, saw, rounds, the desk UI
var _spawner: Node       # ShellSpawner: sequenceArray, read for its SIZE only
var _items: Node         # ItemManager: itemSpawnParent holds every item on the table
var _ai: Node            # DealerIntelligence
var _interaction: Node   # ItemInteraction: the player's hands
var _dialogue: Node      # Dialogue used by BurnerPhone
var _examiners: Array[Node] = []  # ShellExamine: the shell the player's magnifier shows
var _search_in := 0.0
var _mode := ""

# ---- what we saw last frame ----
var _shell_count := 0
var _on_table := {}           # item node -> [side, item]
var _inventory := {}          # "Player"/"Dealer" -> { item: count }
var _last_state := ""
var _desk_visible := false

# ---- things in progress ----
var _pending_shot := {}       # shooter, target, hp_before, damage, sent
var _beer_by := ""            # who is drinking a beer right now
var _await_magnifier := 0.0   # seconds left to catch the player's magnifier result
var _await_phone := 0.0       # seconds left to catch the player's burner phone message
var _phone_texts := {}        # every message the phone can show -> [position, shell]
var _adrenaline_by := ""      # side that used adrenaline and may be about to steal
var _adrenaline_wait := 0.0
var _medicine := {}           # message, hp_before, wait

# ---- walkthrough: the intro, then the match (see _watch_phase) ----
const PHASE_SECONDS := 0.25   # how often to look
# The intro's phases, in the order they happen. Rounds, Items and Charges share a rank: the health
# counter shows the round, then the box comes, then the counter boots up again for the charges.
const TABLE_PHASES := {"Door": 0, "Pills": 0, "Revived": 0, "Hallway": 1, "Seat": 2, "Waiver": 3, "God": 3, "Rounds": 4, "Items": 4, "ItemsFull": 4, "Charges": 4, "Loading": 5, "Table": 6}
const SPLASH_SECONDS := 6.5     # the logo is gone by then; the game's own intro timer runs to 9
const LAST_ROUND := 2         # PlayerData.currentBatchIndex of the third and final round
const PLAYER_SLOTS := 8       # the player's item grid (ItemManager.GrabItem checks for 8)
# Once the match reaches one of these, only the phases listed may follow it at this table.
const MATCH_NEXT := {
	# Between a round won and the next round's box the game sets the new health with the camera
	# away from the counter: hold the win until the counter, the box or the shells.
	"RoundWon": ["FinalRound", "Rounds", "Items", "ItemsFull", "God", "Charges", "Loading", "Table"],
	"FinalRound": ["Rounds", "Items", "ItemsFull", "God", "Charges", "Loading", "Table"],
	"Won": ["DoubleOrNothing", "CashOut", "Savor", "Ending"],
	"DoubleOrNothing": ["Won", "Rounds", "Items", "ItemsFull", "Charges", "Loading", "Table", "CashOut", "Savor", "Ending"],
	"CashOut": ["Savor", "Ending"],
	"Savor": ["Ending"],
	"Ending": [], "Lost": [], "Died": [],
}
var _phase := ""              # last phase sent: "Splash", "Menu", a TABLE_PHASES or match name, or "" (nothing known)
var _phase_round := 0         # the round (1-3) sent with it, or 0
var _phase_in := 0.0
var _intro: Node              # IntroManager: the restroom and the two doors
var _saw_backroom_door := false
var _past_intro := false      # the shells have been out at this table
var _round := 0               # PlayerData.currentBatchIndex of the round being played
# ShellSpawner.sequenceArray as the dealer went down: shells left over from the round won, kept
# (not in play) until the next round's MainShellRoutine replaces the array.
var _spent_shells = null
# This load's box was out: the health counter now boots up for the charges, not the round.
var _after_box := false
var _saw_cash_lid := false    # the cash briefcase's lid could be opened
var _desk_since_load := false # the player has had a turn with the shells of the last load
var _picks := ""              # "picked/of" last sent while the item box is out (see _watch_picks)
var _waiver_name := ""        # the name last sent from the waiver machine (see _watch_name)


func _ready() -> void:
	process_mode = Node.PROCESS_MODE_ALWAYS  # keep the connection alive on the pause menu


func _process(delta: float) -> void:
	_update_connection(delta)
	_watch_volume(delta)
	_update_game_nodes(delta)
	if is_instance_valid(_rm):
		_observe(delta)
	_flush()


# =============================================================================================
# Connection: retry quietly every RETRY_SECONDS until the advisor is listening.
# =============================================================================================

func _update_connection(delta: float) -> void:
	_peer.poll()
	var status := _peer.get_status()
	if status == StreamPeerTCP.STATUS_CONNECTED:
		if not _was_connected:
			_was_connected = true
			_outbox.clear()
			_queue(_hello())
			for line in _since_load:
				_queue(line)
			if _phase != "":
				_queue(_phase_line())  # after the replay, so the walkthrough has the last word
			_last_state = ""        # resend the current table and turn too
			_picks = ""
			_waiver_name = ""       # and the name on the waiver, if one is being typed
			_desk_visible = false
			_cheat = false          # a new connection starts fair; the advisor asks again
			_volume_sent = -1.0     # and is told the game's volume again
			_inbox = ""
		_read_inbox()
		return
	if status == StreamPeerTCP.STATUS_CONNECTING:
		return
	# Not connected (never was, refused, or the advisor closed).
	_was_connected = false
	_retry_in -= delta
	if _retry_in <= 0.0:
		_retry_in = RETRY_SECONDS
		_peer.disconnect_from_host()
		_peer.connect_to_host(HOST, PORT)


# Reads what the advisor sent, without waiting. Only {"type":"cheat","on":true|false} means anything.
func _read_inbox() -> void:
	var available := _peer.get_available_bytes()
	if available <= 0:
		return
	var result: Array = _peer.get_partial_data(available)
	if result[0] != OK:
		return
	_inbox += (result[1] as PackedByteArray).get_string_from_utf8()
	if _inbox.length() > MAX_INBOX:
		_inbox = ""  # not something the advisor sends; drop it
		return
	while _inbox.contains("\n"):
		var at := _inbox.find("\n")
		var line := _inbox.substr(0, at)
		_inbox = _inbox.substr(at + 1)
		var message = JSON.parse_string(line)
		if message is Dictionary and message.get("type") == "cheat":
			_cheat = message.get("on") == true
			_cheat_order = null  # switched on: send the order at once (see _watch_cheat)


# The game's volume: its master audio bus (where the game's own volume setting goes), 0 while it
# is muted. Sent on connecting, whenever it changes, and every few seconds anyway, so the
# overlay's sounds come back even if a line was lost or the overlay restarted. Not replayed.
func _watch_volume(delta: float) -> void:
	if not _was_connected:
		return
	_volume_in -= delta
	if _volume_in > 0.0 and _volume_sent >= 0.0:
		return
	_volume_in = VOLUME_SECONDS
	var level := 0.0
	if not AudioServer.is_bus_mute(0):
		level = clampf(db_to_linear(AudioServer.get_bus_volume_db(0)), 0.0, 1.0)
	level = snappedf(level, 0.01)
	_volume_resend_in -= VOLUME_SECONDS
	if level != _volume_sent or _volume_resend_in <= 0.0:
		_volume_sent = level
		_volume_resend_in = VOLUME_RESEND
		_queue(JSON.stringify({"type": "volume", "level": level}))


func _hello() -> String:
	return JSON.stringify({"type": "hello", "version": PROTOCOL_VERSION, "mode": _mode if _mode != "" else "unsupported"})


func _send(message: Dictionary) -> void:
	var line := JSON.stringify(message)
	if message.get("type") == "load":
		_since_load.clear()
	if _since_load.size() < MAX_REPLAY:
		_since_load.append(line)
	if _was_connected:
		_queue(line)


func _queue(line: String) -> void:
	_outbox.append_array((line + "\n").to_utf8_buffer())
	if _outbox.size() > MAX_OUTBOX:
		_drop_connection()  # the advisor isn't reading; reconnecting replays what matters


# Sends as much as the socket takes right now, without ever waiting.
func _flush() -> void:
	if not _was_connected or _outbox.is_empty():
		return
	var result: Array = _peer.put_partial_data(_outbox)
	if result[0] != OK:
		_drop_connection()
		return
	var sent: int = result[1]
	if sent > 0:
		_outbox = _outbox.slice(sent)


func _drop_connection() -> void:
	_outbox.clear()
	_was_connected = false
	_peer.disconnect_from_host()
	_retry_in = RETRY_SECONDS


# =============================================================================================
# Finding the game's managers. They live in the main scene, which is rebuilt after every death,
# so look again whenever the RoundManager we had is gone.
# =============================================================================================

func _update_game_nodes(delta: float) -> void:
	if is_instance_valid(_rm):
		return
	_search_in -= delta
	if _search_in > 0.0:
		return
	_search_in = 1.0

	var root := get_tree().root
	var rm := _find_by_script(root, "res://scripts/RoundManager.gd")
	var mode := "singleplayer" if rm != null else "unsupported"
	if mode != _mode:
		_mode = mode
		if _was_connected:
			_queue(_hello())
	if rm == null:
		# No table: the main menu, or a scene with nothing to say (death screen, multiplayer).
		# "Splash" while the menu plays its opening logo (MenuManager.viewing_intro, until
		# FinishIntro), then "Menu".
		var menu := _find_by_script(root, "res://scripts/MenuManager.gd")
		if menu == null:
			_set_phase("")
		else:
			var shown = menu.get("t")  # seconds the intro has run (MenuManager.T); it ends itself at 9
			var splash: bool = menu.get("viewing_intro") == true and not (shown is float and shown >= SPLASH_SECONDS)
			_set_phase("Splash" if splash else "Menu")
		return

	_rm = rm
	_intro = _find_by_script(root, "res://scripts/IntroManager.gd")
	_saw_backroom_door = false
	_saw_cash_lid = false
	_desk_since_load = false
	_past_intro = false
	_spent_shells = null
	_phase = ""          # a new table: the walkthrough starts again (sent by _watch_phase)
	_phase_round = 0
	_phase_in = 0.0
	_spawner = _node(rm.get("shellSpawner"))
	_items = _node(rm.get("itemManager"))
	_ai = _node(rm.get("dealerAI"))
	_interaction = _node(_items.get("interaction")) if _items else null
	var phone := _find_by_script(root, "res://scripts/BurnerPhone.gd")
	_dialogue = _node(phone.get("dia")) if phone else null
	_examiners.clear()
	_find_all_by_script(root, "res://scripts/ShellExamine.gd", _examiners)

	# Shots: the shotgun animation says who shoots whom, before the shell fires. The player's and
	# the dealer's scripts each hold a reference to it; connect to both in case they differ.
	var shooting := _find_by_script(root, "res://scripts/ShotgunShooting.gd")
	for source in [_ai, shooting]:
		var anim = source.get("animator_shotgun") if is_instance_valid(source) else null
		if anim is AnimationPlayer and not anim.animation_started.is_connected(_on_shotgun_animation):
			anim.animation_started.connect(_on_shotgun_animation)
	# The player's hands say which item the player is using (beer, magnifier, phone).
	var hands = _interaction.get("animator_playerHands") if _interaction else null
	if hands is AnimationPlayer and not hands.animation_started.is_connected(_on_player_hands_animation):
		hands.animation_started.connect(_on_player_hands_animation)

	_shell_count = _sequence_size()
	_read_table()
	_last_state = ""
	_desk_visible = false
	_pending_shot = {}
	_beer_by = ""
	_adrenaline_by = ""
	_medicine = {}


func _find_by_script(node: Node, path: String) -> Node:
	var script = node.get_script()
	if script != null and script.resource_path == path:
		return node
	for child in node.get_children():
		var found := _find_by_script(child, path)
		if found != null:
			return found
	return null


func _find_all_by_script(node: Node, path: String, into: Array[Node]) -> void:
	var script = node.get_script()
	if script != null and script.resource_path == path:
		into.append(node)
	for child in node.get_children():
		_find_all_by_script(child, path, into)


func _node(value) -> Node:
	return value if is_instance_valid(value) and value is Node else null


# =============================================================================================
# Watching the game, once per frame.
# =============================================================================================

func _observe(delta: float) -> void:
	_watch_shells()
	_watch_cheat()
	_watch_items(delta)
	_watch_reveals(delta)
	_watch_state()
	_watch_turn()
	_watch_phase(delta)
	_watch_name()
	_watch_picks()


func _on_shotgun_animation(anim_name: StringName) -> void:
	var who = SHOT_ANIMATIONS.get(String(anim_name))
	if who == null or not is_instance_valid(_rm):
		return
	_pending_shot = {
		"shooter": who[0], "target": who[1], "hp_before": _hp(who[1]),
		"damage": int(_rm.get("currentShotgunDamage")), "sent": false,
	}
	_medicine_done()  # whatever the medicine did, it's done before anyone shoots


func _on_player_hands_animation(anim_name: StringName) -> void:
	match String(anim_name):
		"player use beer":
			_beer_by = "Player"
		"player use magnifier":
			_await_magnifier = 10.0
		"player use burner phone":
			_await_phone = 12.0
			_build_phone_texts()


# --- shells -----------------------------------------------------------------------------------

func _watch_shells() -> void:
	# A live shot shows on the health counter before the shell leaves the gun, and a killing shot
	# may end the game before it leaves at all, so report it as soon as the HP drops.
	if not _pending_shot.is_empty() and not _pending_shot["sent"] \
			and _hp(_pending_shot["target"]) < _pending_shot["hp_before"]:
		_watch_state()  # the new HP first, so the advisor knows whether anyone is left to take a turn
		_send_shot(true)

	var count := _sequence_size()
	if count > _shell_count:
		_send_load()
	elif count == _shell_count - 1:
		_shell_left()
	_shell_count = count


# Cheat mode only: the real shells in the gun, chambered first, whenever they change (a load, a
# shell leaving, an inverter flipping the chambered one). Queued straight to the advisor and kept
# out of the reconnect replay, so a fair connection never gets an old order.
func _watch_cheat() -> void:
	if not _cheat or not _was_connected:
		return
	var sequence = _sequence()
	if not (sequence is Array) or not _shells_in_play():
		_cheat_order = null  # the next load is sent even if it happens to match the last one
		return
	var order: Array = []
	for shell in sequence:
		order.append("Live" if str(shell).to_lower() == "live" else "Blank")
	if order == _cheat_order:
		return
	_cheat_order = order
	_queue(JSON.stringify({"type": "shells", "order": order}))


func _send_load() -> void:
	var rounds = _rm.get("roundArray")
	var index = _rm.get("currentRound")
	if not (rounds is Array) or not (index is int) or index >= rounds.size() or rounds[index] == null:
		return
	var current = rounds[index]  # RoundClass: the counts the game announces at load
	var per_box = current.get("numberOfItemsToGrab")  # this load's box, which the next load repeats
	_read_table()
	_pending_shot = {}
	_beer_by = ""
	_desk_since_load = false
	_send({
		"type": "load", "live": int(current.get("amountLive")), "blank": int(current.get("amountBlank")),
		"playerHp": _hp("Player"), "dealerHp": _hp("Dealer"), "maxHp": _max_hp(),
		"playerItems": _inventory.get("Player", {}), "dealerItems": _inventory.get("Dealer", {}),
		"itemsPerBox": int(per_box) if per_box is int else 0,
	})


func _shell_left() -> void:
	if not _pending_shot.is_empty():
		if not _pending_shot["sent"]:
			_send_shot(false)  # the HP never dropped: it was a blank
		_pending_shot = {}
		return
	if _beer_by == "":
		return  # not a shot or a beer: the game clearing the gun for the next round

	# A beer racked it out. The ejected shell is drawn in its colour.
	var manager: Node = null
	if _beer_by == "Player" and is_instance_valid(_interaction):
		manager = _node(_interaction.get("shellEject_player"))
	elif _beer_by == "Dealer" and is_instance_valid(_ai):
		manager = _node(_ai.get("shellEject_dealer"))
	_send({"type": "eject", "by": _beer_by, "result": _ejected_colour(manager)})
	_beer_by = ""


func _send_shot(live: bool) -> void:
	_pending_shot["sent"] = true
	_send({
		"type": "shot", "shooter": _pending_shot["shooter"], "target": _pending_shot["target"],
		"result": "Live" if live else "Blank", "damage": _pending_shot["damage"] if live else 0,
	})


func _ejected_colour(manager: Node):
	if manager == null:
		return null
	var mesh = manager.get("mesh")
	if not (mesh is MeshInstance3D):
		return null
	return _shell_colour(mesh, manager)


# "Live" or "Blank" by the material the shell's mesh is drawn with (source's mat_live / mat_blank), or null.
func _shell_colour(mesh: MeshInstance3D, source: Node):
	var shown = mesh.get_surface_override_material(1)
	if shown != null and shown == source.get("mat_live"):
		return "Live"
	if shown != null and shown == source.get("mat_blank"):
		return "Blank"
	return null


# --- items ------------------------------------------------------------------------------------

func _watch_items(delta: float) -> void:
	# Used items are freed by the game (queue_free). Items that merely moved off the table, as when
	# it is cleared between batches, are still valid nodes and don't count as used.
	for holder in _on_table:
		if not is_instance_valid(holder) or holder.is_queued_for_deletion():
			_item_used(_on_table[holder][0], _on_table[holder][1])
	_read_table()

	if _adrenaline_by != "":
		_adrenaline_wait -= delta
		var stealing: bool = is_instance_valid(_interaction) and bool(_interaction.get("stealing"))
		if _adrenaline_wait <= 0.0 and not stealing:  # took nothing (the steal timer ran out)
			_send({"type": "item", "by": _adrenaline_by, "item": "Adrenaline"})
			_adrenaline_by = ""
	if not _medicine.is_empty():
		_medicine["wait"] -= delta
		if _hp(_medicine["message"]["by"]) != _medicine["hp_before"] or _medicine["wait"] <= 0.0:
			_medicine_done()


func _item_used(side: String, item: String) -> void:
	if item == "Adrenaline":
		_adrenaline_by = side  # reported together with whatever gets stolen
		_adrenaline_wait = 8.0 if side == "Player" else 12.0
		return
	var by := side
	var message := {"type": "item", "by": side, "item": item}
	if _adrenaline_by != "" and side != _adrenaline_by:
		by = _adrenaline_by  # an item left the OTHER side: it was stolen and used
		message = {"type": "item", "by": by, "item": "Adrenaline", "stolen": item}
		_adrenaline_by = ""
	if item == "ExpiredMedicine":
		_medicine = {"message": message, "hp_before": _hp(by), "wait": 9.0}  # report once HP moves
		return
	if item == "Beer" and by == "Dealer":
		_beer_by = "Dealer"
	_send(message)
	if item == "Inverter":
		_send({"type": "invert", "by": by})


func _medicine_done() -> void:
	if _medicine.is_empty():
		return
	var message: Dictionary = _medicine["message"]
	var hp := _hp(message["by"])
	if hp != _medicine["hp_before"]:
		message["medicine"] = "Healed" if hp > _medicine["hp_before"] else "Hurt"
	_send(message)
	_medicine = {}


# Items on the table. Each is a child of ItemManager.itemSpawnParent whose second child is an
# InteractionBranch with itemName and isPlayerSide. Fills _on_table and _inventory.
func _read_table() -> void:
	_on_table = {}
	_inventory = {"Player": {}, "Dealer": {}}
	var parent = _items.get("itemSpawnParent") if is_instance_valid(_items) else null
	if not (parent is Node):
		return
	var in_hand = _items.get("activeItem")  # an item the player is still carrying from the briefcase
	for holder in parent.get_children():
		if holder.is_queued_for_deletion() or holder.get_child_count() < 2:
			continue
		var branch = holder.get_child(1)
		var item = ITEM_NAMES.get(str(branch.get("itemName")))
		if item == null:
			continue
		var players := bool(branch.get("isPlayerSide"))
		if not players and is_instance_valid(in_hand) and holder == in_hand:
			continue
		var side := "Player" if players else "Dealer"
		_on_table[holder] = [side, item]
		_inventory[side][item] = _inventory[side].get(item, 0) + 1


# --- the player's own reveals ------------------------------------------------------------------

func _watch_reveals(delta: float) -> void:
	if _await_magnifier > 0.0:
		_await_magnifier -= delta
		for examiner in _examiners:
			var colour = _examined_colour(examiner)
			if colour != null:
				_send({"type": "reveal", "position": 0, "shell": colour, "source": "MagnifyingGlass"})
				_await_magnifier = 0.0
				break
	if _await_phone > 0.0:
		_await_phone -= delta
		var label = _dialogue.get("dialogueUI") if is_instance_valid(_dialogue) else null
		if label is Label and label.visible and _phone_texts.has(label.text):
			var found: Array = _phone_texts[label.text]
			_send({"type": "reveal", "position": found[0], "shell": found[1], "source": "BurnerPhone"})
			_await_phone = 0.0


# ShellExamine shows the chambered shell in the player's hand, coloured live or blank.
func _examined_colour(examiner: Node):
	if not is_instance_valid(examiner):
		return null
	var shell_parent = examiner.get("shellParent")
	var mesh = examiner.get("mesh")
	if not (shell_parent is Node3D and shell_parent.visible and mesh is MeshInstance3D):
		return null
	return _shell_colour(mesh, examiner)


# The burner phone puts "<Nth shell>\n... <live/blank>" on screen (BurnerPhone.SendDialogue).
# Build every message it could show, the same way the game does (so any language works).
func _build_phone_texts() -> void:
	_phone_texts = {}
	for position in range(1, 7):  # SEQUENCE2..SEQUENCE7 = the 2nd..7th shell
		var which := tr(tr("SEQUENCE%d" % (position + 1)))
		_phone_texts[which + "\n... " + tr(tr("LIVEROUND") % "")] = [position, "Live"]
		_phone_texts[which + "\n... " + tr(tr("BLANKROUND") % "")] = [position, "Blank"]


# --- table state and turn -----------------------------------------------------------------------

func _watch_state() -> void:
	var state := _state_message()
	var line := JSON.stringify(state)
	if line != _last_state:
		_last_state = line
		_send(state)


func _state_message() -> Dictionary:
	# The game keeps "cuffed" true during the skipped turn too; the advisor wants "will skip next turn".
	var player_cuffed := bool(_rm.get("playerCuffed")) and not bool(_rm.get("playerAboutToBreakFree"))
	var dealer_cuffed := bool(_rm.get("dealerCuffed")) and not (is_instance_valid(_ai) and bool(_ai.get("dealerAboutToBreakFree")))
	return {
		"type": "state", "playerHp": _hp("Player"), "dealerHp": _hp("Dealer"), "maxHp": _max_hp(),
		"playerItems": _inventory.get("Player", {}), "dealerItems": _inventory.get("Dealer", {}),
		"playerCuffed": player_cuffed, "dealerCuffed": dealer_cuffed,
		"playerCuffsOn": bool(_rm.get("playerCuffed")), "dealerCuffsOn": bool(_rm.get("dealerCuffed")),
		"sawActive": bool(_rm.get("barrelSawedOff")),
		# Double or nothing: its dealer shoots by the shell counts instead of a coin flip.
		"doubleOrNothing": _rm.get("endless") == true,
		# The final round of a normal match: at 2 HP or less a side's wire is cut and it can't heal.
		"suddenDeath": _batch_index() == LAST_ROUND and _rm.get("endless") != true,
	}


# The game shows the shotgun button (RoundManager.SetupDeskUI) whenever the player may act:
# at the start of their turn and again after each item they use.
func _watch_turn() -> void:
	var desk = _rm.get("deskUI_shotgun")
	# is_visible_in_tree, not .visible: the button keeps visible = true while its parent panel is
	# hidden, so only this tells us it is really on screen.
	var visible: bool = is_instance_valid(desk) and desk is CanvasItem and desk.is_visible_in_tree()
	if visible and not _desk_visible:
		_send({"type": "turn", "side": "Player"})
	_desk_visible = visible
	if visible:
		_desk_since_load = true


# --- the intro, step by step -------------------------------------------------------------------
# Where the player is before the first load, read from what the game's own scripts switch on:
#   Door     the restroom (IntroManager), until the backroom door has been used
#   Pills    instead of Door while double or nothing's pills can still be taken (see _pills_offered)
#   Hallway  through the bathroom door (IntroManager.animator_camera "camera exit bathroom"), the
#            club's music opening up, until the backroom door is used
#   Seat    IntroManager.intbranch_backroomdoor was clickable and no longer is: walking in to the
#            table, the dealer arriving
#   Waiver   Signature (RoundManager.sign) offers the waiver (intrbranch_waiver clickable) or shows
#            the name machine (btnParent_signature / parent_signatureMachineMainParent)
#   God      the same, while the letters typed spell GOD (the game refuses it, with an achievement)
#   Charges  the round is being set up (RoundManager.lerping, or the waiver just signed): the camera
#            is on the health counter (RoundManager.RoundIndicator, HealthCounter.Bootup); it holds
#            until the box or the shells (see _setup_phase)
#   Items    the item briefcase is out (CompartmentManager "show briefcase"); ItemsFull while the
#            player's slots are all taken (see _items_phase)
#   Loading  the shells shown are put away (ShellSpawner "hide shells") and the dealer loads them
#            (ShellLoader.LoadShells), until the shotgun is back on the table (see _shells_phase)
#   Table    the player's first turn with those shells (RoundManager.SetupDeskUI): the advice
#   Revived  instead of Door after dying in round 1 or 2 (PlayerData.playerEnteringFromDeath, the
#            same flag IntroManager uses to play the defibrillator revival), with the round number
# Intro phases only move forward at one table (a new table starts over), so a step that briefly
# looks like an earlier one never sends the player back.
#
# Once the shells have been out, the match (see _match_phase) goes back and forth instead: round 2
# loads after round 1 is won. "Round" is what the game shows on its round indicator
# (PlayerData.currentBatchIndex + 1); the game's own "rounds" are our loads.

func _watch_phase(delta: float) -> void:
	# The backroom door and the cash lid are checked every frame, so a quick click is never missed.
	var door_open := _backroom_door_open()
	if door_open:
		_saw_backroom_door = true  # only IntroManager.Interaction_BackroomDoor turns it off again
	if _cash_lid_open():
		_saw_cash_lid = true       # only BriefcaseMachine.OpenLid turns it off again
	_phase_in -= delta
	if _phase_in > 0.0:
		return
	_phase_in = PHASE_SECONDS
	if _past_intro:
		var phase := _match_phase()
		var allowed = MATCH_NEXT.get(_phase)
		if phase != "" and (allowed == null or phase in allowed):
			var number := 0
			if phase == "RoundWon" or phase == "Died":
				number = _round + 1
			_set_phase(phase, number)
		return
	var detected := _table_phase(_saw_backroom_door and not door_open)
	var rank: int = TABLE_PHASES.get(detected, -1)
	var current: int = TABLE_PHASES.get(_phase, -1)
	if detected != "" and rank >= current:
		if detected == "Table":
			_past_intro = true
			_round = _batch_index()
		_set_phase(detected, _batch_index() + 1 if detected == "Revived" else 0)


func _table_phase(through_backroom_door: bool) -> String:
	if _sequence_size() > 0:
		return _shells_phase()
	if _rm.get("lerping") == true or _camera_socket() == "health counter" \
			or ((_phase == "Waiver" or _phase == "God") and _waiver_signed()):
		return _setup_phase()
	if _waiver_open(through_backroom_door):
		return "God" if _typed_name() == "god" else "Waiver"
	if through_backroom_door:
		return "Seat"
	if _in_hallway():
		return "Hallway"
	if _revived():
		return "Revived"
	return "Pills" if _pills_offered() else "Door"


# After the intro, checked in this order:
#   Died / Lost      health_player is 0. Lost when DeathManager.MainDeathRoutine ends the match: the
#                    player's wire is cut (RoundManager.wireIsCut_player) or in double or nothing
#   RoundWon / Won   health_opponent is 0; Won in the last round. It stays 0 through everything
#                    after the last round, so only then look for:
#     Savor / Ending   BriefcaseMachine.intbranch_lid was clickable and no longer is (OpenLid: the
#                      camera pans to the cash); Ending once EndingManager shows label_congrats
#     CashOut          the cash briefcase's latches or lid are clickable (BriefcaseMachine.MainRoutine)
#     DoubleOrNothing  RoundManager.intbranch_yes is clickable (BeginScoreLerp until Response)
#   Loading / Table  shells in the gun, both alive, as in the intro. Not the shells left over from a
#                    round won: they stay in ShellSpawner.sequenceArray through the next box
#   FinalRound       between loads of the last round, before the defibrillator cutter is set up
#                    (RoundManager.defibCutterReady), not in double or nothing (RoundManager.endless)
#   Items / Charges  as in the intro; Reload when the gun runs dry mid-round
func _match_phase() -> String:
	if _hp("Player") <= 0:
		return "Lost" if _rm.get("wireIsCut_player") == true or _rm.get("endless") == true else "Died"
	if _hp("Dealer") <= 0:
		_spent_shells = _sequence()
		# "Yes" to double or nothing starts over at round 1 at once; "no" leaves the index alone.
		if _phase in ["DoubleOrNothing", "Rounds"] and _batch_index() == 0:
			return "Rounds"
		if _round < LAST_ROUND:
			return "RoundWon"
		if _saw_cash_lid and not _cash_lid_open():
			return "Ending" if _congrats_shown() else "Savor"
		var brief = _rm.get("brief")
		if _cash_lid_open() or (is_instance_valid(brief) \
				and (_allowed(brief.get("intbranch_L")) or _allowed(brief.get("intbranch_R")))):
			return "CashOut"
		if _allowed(_rm.get("intbranch_yes")):
			return "DoubleOrNothing"
		return "Won"
	# Only while both are alive: after a win the game moves on to the next round before the new
	# health is set, and the round just won must keep its number. The new health comes before the
	# next box (RoundManager.MainBatchSetup), the new shells after it.
	_round = _batch_index()
	if _shells_in_play():
		return _shells_phase()
	if _round == LAST_ROUND and _rm.get("endless") != true and _rm.get("defibCutterReady") != true:
		return "FinalRound"
	return _setup_phase()


# Before the shells, in the intro and between loads: "Items" / "God" while the box is out,
# "Rounds" while the camera is on the health counter, then (or right after the waiver) held
# until the box or the shells. "Reload" when the gun ran dry mid-round; "" for no change.
func _setup_phase() -> String:
	if _briefcase_out():
		_after_box = true
		return _items_phase()
	if _past_intro and _phase in ["Table", "Reload"]:
		return "Reload"  # first, as a last live shot also shows on the health counter
	var counter: bool = _camera_socket() == "health counter"
	if counter and _after_box:
		return "Charges"  # ShellSpawner.MainShellRoutine boots the counter after the box
	if counter or (not _past_intro and _phase in ["Waiver", "God"]):
		return "Rounds"
	return ""


# With shells in play: "Loading" once the shells shown are put away (ShellSpawner.anim_compartment
# "hide shells", then ShellLoader.LoadShells), "Table" from the player's first turn with them
# (ShellLoader ends in RoundManager.SetupDeskUI), "" while they are still on show.
func _shells_phase() -> String:
	_after_box = false
	if _desk_since_load:
		return "Table"
	var anim = _spawner.get("anim_compartment") if is_instance_valid(_spawner) else null
	if anim is AnimationPlayer and anim.assigned_animation == "hide shells":
		return "Loading"
	return ""


# CameraManager.activeSocket: where RoundManager last sent the camera (BeginLerp), or "".
func _camera_socket() -> String:
	var camera = _rm.get("camera")
	var socket = camera.get("activeSocket") if is_instance_valid(camera) else null
	return socket if socket is String else ""


# EndingManager.label_congrats: the congratulations screen after the zoom on the cash.
func _congrats_shown() -> bool:
	var brief = _rm.get("brief")
	var ending = brief.get("ending") if is_instance_valid(brief) else null
	return is_instance_valid(ending) and _shown(ending.get("label_congrats"))


# "Items", or "God" while the rare form from the item box is in the player's hands
# (ItemManager.GrabSpook plays speaker_god for those few seconds), or "ItemsFull" once all the
# player's slots are taken (ItemManager.numberOfOccupiedGrids == 8: GrabItem puts the next item
# back, says "NO SPACE" and ends the handout).
func _items_phase() -> String:
	var god = _items.get("speaker_god") if is_instance_valid(_items) else null
	if god is AudioStreamPlayer2D and god.playing:
		return "God"
	var used = _items.get("numberOfOccupiedGrids") if is_instance_valid(_items) else null
	return "ItemsFull" if used is int and used >= PLAYER_SLOTS else "Items"


func _cash_lid_open() -> bool:
	var brief = _rm.get("brief")
	return is_instance_valid(brief) and _allowed(brief.get("intbranch_lid"))


func _batch_index() -> int:
	var data = _rm.get("playerData")
	var index = data.get("currentBatchIndex") if is_instance_valid(data) else null
	return index if index is int else 0


func _revived() -> bool:
	var data = _rm.get("playerData")
	return is_instance_valid(data) and data.get("playerEnteringFromDeath") == true \
		and data.get("enteringFromTrueDeath") != true


# Double or nothing is unlocked (IntroManager.allowingPills: the save's pills file exists, not after
# a death), not taken yet (RoundManager.endless, set by Endless.SetupEndless), and the player is
# still in the restroom (the camera hasn't left it through the bathroom door).
func _pills_offered() -> bool:
	if not is_instance_valid(_intro) or _intro.get("allowingPills") != true or _rm.get("endless") == true:
		return false
	var camera = _intro.get("animator_camera")
	return camera is AnimationPlayer and camera.assigned_animation != "camera exit bathroom"


# Out of the restroom: IntroManager.Interaction_BathroomDoor plays "camera exit bathroom" and the
# camera stays there until Interaction_BackroomDoor plays "camera enter backroom".
func _in_hallway() -> bool:
	var camera = _intro.get("animator_camera") if is_instance_valid(_intro) else null
	return camera is AnimationPlayer and camera.assigned_animation == "camera exit bathroom"


func _backroom_door_open() -> bool:
	return is_instance_valid(_intro) and _allowed(_intro.get("intbranch_backroomdoor"))


func _waiver_open(through_backroom_door: bool) -> bool:
	# Only once the player is past the backroom door, in case the scene leaves any of these on.
	if not through_backroom_door:
		return false
	var signature = _rm.get("sign")
	if not is_instance_valid(signature):
		return false
	if _shown(signature.get("btnParent_signature")) or _shown(signature.get("parent_signatureMachineMainParent")):
		return true
	return _allowed(signature.get("intrbranch_waiver"))


# The name on the waiver machine so far (SignatureManager.letterArray), lower case.
func _typed_name() -> String:
	var signature = _rm.get("sign")
	var letters = signature.get("letterArray") if is_instance_valid(signature) else null
	if not (letters is Array):
		return ""
	var typed := ""
	for letter in letters:
		if is_instance_valid(letter) and letter is Label3D:
			typed += letter.text
	return typed.to_lower()


# The name on the waiver machine as the player types it (SignatureManager.letterArray, up to six
# letters), sent whenever it changes while the machine is up: {"type":"name","name":"ab"}, then ""
# once it is put away. Like the phase it is not part of the load replay; after a reconnect it is
# sent again (see _update_connection).
func _watch_name() -> void:
	var signature = _rm.get("sign")
	var typed := ""
	if is_instance_valid(signature) and _shown(signature.get("parent_signatureMachineMainParent")):
		typed = _typed_name()
	if typed == _waiver_name:
		return
	_waiver_name = typed
	if _was_connected:
		_queue(JSON.stringify({"type": "name", "name": typed}))


# How many items the player has taken from the box out of how many the round allows
# (ItemManager.numberOfItemsGrabbed, RoundClass.numberOfItemsToGrab): {"type":"picks","picks":"1/4"},
# then "" once the box is put away.
func _watch_picks() -> void:
	var picks := ""
	if _briefcase_out():
		var rounds = _rm.get("roundArray")
		var current = _rm.get("currentRound")
		var picked = _items.get("numberOfItemsGrabbed")
		if rounds is Array and current is int and current >= 0 and current < rounds.size() and picked is int:
			var allowed = rounds[current].get("numberOfItemsToGrab")
			if allowed is int and allowed > 0:
				picks = "%d/%d" % [mini(picked, allowed), allowed]
	if picks == _picks:
		return
	_picks = picks
	if _was_connected:
		_queue(JSON.stringify({"type": "picks", "picks": picks}))


func _waiver_signed() -> bool:
	var data = _rm.get("playerData")
	return is_instance_valid(data) and data.get("hasSignedWaiver") == true


func _briefcase_out() -> bool:
	var compartment = _items.get("comp") if is_instance_valid(_items) else null
	var anim = compartment.get("animator_briefcase") if is_instance_valid(compartment) else null
	return is_instance_valid(anim) and anim is AnimationPlayer and anim.assigned_animation == "show briefcase"


func _set_phase(phase: String, number: int = 0) -> void:
	if phase == _phase and number == _phase_round:
		return
	_phase = phase
	_phase_round = number
	if phase != "" and _was_connected:
		_queue(_phase_line())  # not part of the load replay: on reconnect only the latest is sent


# {"type":"phase","phase":"RoundWon","round":1}; "round" only when the phase has one.
func _phase_line() -> String:
	var message := {"type": "phase", "phase": _phase}
	if _phase_round > 0:
		message["round"] = _phase_round
	return JSON.stringify(message)


# An InteractionBranch the player can click right now.
func _allowed(branch) -> bool:
	return is_instance_valid(branch) and branch is Node and branch.get("interactionAllowed") == true


func _shown(node) -> bool:
	if not is_instance_valid(node):
		return false
	if node is CanvasItem or node is Node3D:
		return node.is_visible_in_tree()
	return false


# --- small helpers ---------------------------------------------------------------------------

# ShellSpawner.sequenceArray (the shells in the gun), or null.
func _sequence():
	return _spawner.get("sequenceArray") if is_instance_valid(_spawner) else null


func _sequence_size() -> int:
	var sequence = _sequence()
	return sequence.size() if sequence is Array else 0


# Shells in the gun that belong to the round being played (see _spent_shells).
func _shells_in_play() -> bool:
	var sequence = _sequence()
	return sequence is Array and sequence.size() > 0 and not is_same(sequence, _spent_shells)


func _hp(side: String) -> int:
	var value = _rm.get("health_player" if side == "Player" else "health_opponent")
	return int(value) if value != null else 0


func _max_hp() -> int:
	var rounds = _rm.get("roundArray")
	if rounds is Array and rounds.size() > 0 and rounds[0] != null:
		return int(rounds[0].get("startingHealth"))
	return max(_hp("Player"), _hp("Dealer"))
