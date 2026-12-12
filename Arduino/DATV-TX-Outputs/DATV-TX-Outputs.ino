// DATV-TX outputs: switch relays / amplifier control lines from DATV-TX over USB.
//
// Load this onto an Arduino Uno / Nano (Arduino IDE: Tools > Board, Port, then Upload), connect it by USB and
// pick its port on DATV-TX's OUTPUTS tab. Pins D2..D5 are the outputs (HIGH = on); drive relays through a
// transistor or a relay module, not straight from the pin.
//
// Commands (115200 baud, one per line):  D2=1  D2=0  (pins 2..13)   OFF  (all off)   K  (keep-alive)
// Safety: if nothing arrives for 5 seconds (DATV-TX closed or crashed, USB unplugged) every output goes off.
//
// Set ACTIVE_LOW to true for relay modules that switch on with a LOW input.

const bool ACTIVE_LOW = false;
const int FIRST_PIN = 2, LAST_PIN = 5;
const unsigned long TIMEOUT_MS = 5000;

unsigned long lastHeard = 0;
String line;

void setOutput(int pin, bool on) {
  digitalWrite(pin, (on != ACTIVE_LOW) ? HIGH : LOW);
}

void allOff() {
  for (int p = FIRST_PIN; p <= LAST_PIN; p++) setOutput(p, false);
}

void setup() {
  for (int p = FIRST_PIN; p <= LAST_PIN; p++) { pinMode(p, OUTPUT); setOutput(p, false); }
  Serial.begin(115200);
  Serial.println("DATV-TX outputs ready (D2-D5)");
  lastHeard = millis();
}

void handle(String cmd) {
  cmd.trim();
  if (cmd.length() == 0) return;
  lastHeard = millis();
  if (cmd == "K") return;
  if (cmd == "OFF") { allOff(); return; }
  if (cmd.charAt(0) == 'D') {
    int eq = cmd.indexOf('=');
    if (eq > 1) {
      int pin = cmd.substring(1, eq).toInt();
      bool on = cmd.substring(eq + 1).toInt() != 0;
      if (pin >= FIRST_PIN && pin <= LAST_PIN) setOutput(pin, on);
    }
  }
}

void loop() {
  while (Serial.available()) {
    char c = Serial.read();
    if (c == '\n' || c == '\r') { handle(line); line = ""; }
    else if (line.length() < 32) line += c;
  }
  if (millis() - lastHeard > TIMEOUT_MS) { allOff(); lastHeard = millis(); }
}
