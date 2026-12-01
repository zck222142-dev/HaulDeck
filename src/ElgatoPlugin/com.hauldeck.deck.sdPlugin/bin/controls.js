// HaulDeck controls. Ids match the HaulDeck game plugin and the HaulDeck app.
// Shared by the plugin (Node) and the settings panel (browser).
(function () {
  const C = [
    ["lights", "Lights", "Lights", "lowbeam|lightparking"],
    ["high_beam", "High Beam", "Lights", "highbeam"],
    ["hazards", "Hazards", "Lights", "hazards"],
    ["beacon", "Beacon", "Lights", "beacon"],
    ["blinker_left", "◀ Blinker", "Lights", "blinkerleft"],
    ["blinker_right", "Blinker ▶", "Lights", "blinkerright"],
    ["light_horn", "Flash", "Lights"],
    ["cabin_light", "Cabin Light", "Lights"],
    ["engine", "Engine", "Truck", "engine"],
    ["electric", "Electric", "Truck", "electric"],
    ["parking_brake", "Park Brake", "Truck", "parkingbrake"],
    ["wipers", "Wipers", "Truck", "wipers"],
    ["horn", "Horn", "Truck"],
    ["air_horn", "Air Horn", "Truck"],
    ["diff_lock", "Diff Lock", "Truck", "difflock"],
    ["cruise", "Cruise", "Cruise & Braking", "cruise"],
    ["cruise_up", "Cruise +", "Cruise & Braking"],
    ["cruise_down", "Cruise −", "Cruise & Braking"],
    ["cruise_resume", "Resume", "Cruise & Braking"],
    ["engine_brake", "Engine Brake", "Cruise & Braking"],
    ["retarder_up", "Retarder +", "Cruise & Braking"],
    ["retarder_down", "Retarder −", "Cruise & Braking"],
    ["trailer_brake", "Trailer Brake", "Cruise & Braking"],
    ["susp_front_up", "Front ▲", "Suspension"],
    ["susp_front_down", "Front ▼", "Suspension"],
    ["susp_rear_up", "Rear ▲", "Suspension"],
    ["susp_rear_down", "Rear ▼", "Suspension"],
    ["susp_reset", "Susp Reset", "Suspension"],
    ["trailer", "Trailer", "Trailer", "trailerconnected"],
    ["lift_axle", "Lift Axle", "Trailer", "liftaxle"],
    ["trailer_lift_axle", "Trl Lift Axle", "Trailer", "trailerliftaxle"],
    ["trailer_susp_up", "Trl Susp ▲", "Trailer"],
    ["trailer_susp_down", "Trl Susp ▼", "Trailer"],
    ["pc_play_pause", "Play/Pause", "Music & PC"],
    ["pc_prev", "⏮ Prev", "Music & PC"],
    ["pc_next", "Next ⏭", "Music & PC"],
    ["pc_app_vol_up", "App Vol +", "Music & PC"],
    ["pc_app_vol_down", "App Vol −", "Music & PC"],
    ["pc_app_mute", "App Mute", "Music & PC"],
    ["pc_sys_vol_up", "PC Vol +", "Music & PC"],
    ["pc_sys_vol_down", "PC Vol −", "Music & PC"],
    ["pc_sys_mute", "PC Mute", "Music & PC"],
  ].map(([id, label, group, on]) => ({ id, label, group, on: on ? on.split("|") : null }));

  // Controls that act while held (starter, horns, suspension…).
  const HOLD = new Set(["engine", "horn", "air_horn", "light_horn", "trailer_brake", "cruise_up", "cruise_down",
    "susp_front_up", "susp_front_down", "susp_rear_up", "susp_rear_down", "trailer_susp_up", "trailer_susp_down"]);

  const api = { CONTROLS: C, HOLD, byId: Object.fromEntries(C.map(c => [c.id, c])) };
  if (typeof module !== "undefined") module.exports = api; else window.HaulDeckControls = api;
})();
