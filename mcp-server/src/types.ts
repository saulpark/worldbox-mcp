export interface Kingdom {
  id: string;
  name: string;
  race: string;
  population: number;
  atWar: boolean;
}

export interface WorldState {
  kingdoms: Kingdom[];
  tick: number;
  activeDisasters: string[];
}

export interface Capability {
  name: string;
  loaded: boolean;
}

export interface CapabilitiesResponse {
  capabilities: Capability[];
}
