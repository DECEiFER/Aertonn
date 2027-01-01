import { createConnection } from "node:net";
import { setTimeout as delay } from "node:timers/promises";

const args = process.argv;
function arg(name) {
    return args[args.indexOf(name) + 1];
}

const streamDeck = new WebSocket("ws://127.0.0.1:" + arg("-port"));
const buttons = new Map();
const transportCommands = new Set(["play", "pause", "next", "stop"]);
const deckLetters = "ABC";
const pipeName = "\\\\.\\pipe\\Aertonn.StreamDeck";
let requests = Promise.resolve();
let polling = false;

function send(event, context, payload) {
    if (streamDeck.readyState === WebSocket.OPEN)
        streamDeck.send(JSON.stringify({ event, context, payload }));
}

function callPipe(request) {
    return new Promise((resolve, reject) => {
        const socket = createConnection(pipeName);
        let connected = false;
        let response = "";
        socket.setEncoding("utf8");
        socket.setTimeout(800, () => socket.destroy(new Error("Broadcast timed out")));
        socket.once("connect", () => {
            connected = true;
            socket.write(JSON.stringify(request) + "\n");
        });
        socket.on("data", data => {
            response += data;
            if (response.length > 32768) {
                socket.destroy(new Error("Response is too large"));
                return;
            }
            const newline = response.indexOf("\n");
            if (newline < 0) return;
            try {
                resolve(JSON.parse(response.slice(0, newline)));
                socket.destroy();
            } catch (error) {
                socket.destroy(error);
            }
        });
        socket.once("error", error => {
            reject(!connected && ["EBUSY", "ENOENT"].includes(error.code) ? null : error);
        });
        socket.once("close", () => reject(new Error("Broadcast closed the connection")));
    });
}

function callBroadcast(request) {
    const next = requests.then(async () => {
        try {
            return await callPipe(request);
        } catch (error) {
            if (error !== null) throw error;
            await delay(35);
            return callPipe(request);
        }
    });
    requests = next.catch(() => {});
    return next;
}

function cartIndex(settings) {
    const { slot: configured = 1 } = settings ?? {};
    const slot = typeof configured === "string" ? Number(configured) : configured;
    return Number.isInteger(slot) && slot >= 1 && slot <= 101 ? slot - 1 : null;
}

function targetDeck(settings) {
    const { deck = 0 } = settings ?? {};
    return Number.isInteger(deck) && deck >= 0 && deck <= deckLetters.length ? deck : null;
}

function transportLabel(command, settings, status) {
    const deck = targetDeck(settings);
    if (deck === null) return "SET\nDECK";
    const suffix = deck === 0 ? "" : " " + deckLetters[deck - 1];
    if (deck !== 0 && status.deckMode !== true)
        return "DECK" + suffix + (status.deckMode === false ? "\nSOLO" : "\nUPDATE");
    const state = deck === 0 ? status.state : status.decks?.[deck - 1];
    const title = command === "pause" && state === "paused" ? "PAUSED"
        : command === "stop" && state === "stopped" ? "STOPPED" : command.toUpperCase();
    return title + suffix + (command === "play" && state === "playing" ? "\nON" : "");
}

function label(button, status) {
    const { command, settings } = button;
    if (!status) return "OFFLINE";
    if (!status.ok) return "LOCKED";
    if (transportCommands.has(command)) return transportLabel(command, settings, status);
    switch (command) {
        case "cart": {
            const index = cartIndex(settings);
            if (index === null) return "SET\nCART";
            const cart = status.carts?.[index];
            return "CART " + (index + 1) + (cart?.playing ? "\nON" : cart?.loaded ? "" : "\nEMPTY");
        }
        case "mode": return status.mode.toUpperCase();
        default: return command.toUpperCase();
    }
}

async function refresh() {
    if (polling || buttons.size === 0) return;
    polling = true;
    try {
        const status = await callBroadcast({ cmd: "state" }).catch(() => null);
        for (const [context, button] of buttons) {
            const title = label(button, status);
            if (title === button.title) continue;
            button.title = title;
            send("setTitle", context, { title, target: 0 });
        }
    } finally {
        polling = false;
    }
}

streamDeck.addEventListener("open", () => {
    streamDeck.send(JSON.stringify({ event: arg("-registerEvent"), uuid: arg("-pluginUUID") }));
});

streamDeck.addEventListener("message", async ({ data }) => {
    const { event, action, context, payload } = JSON.parse(data);
    switch (event) {
        case "willAppear":
            buttons.set(context, { command: action.split(".").at(-1), settings: payload.settings });
            void refresh();
            break;
        case "willDisappear":
            buttons.delete(context);
            break;
        case "didReceiveSettings":
            if (buttons.has(context)) buttons.get(context).settings = payload.settings;
            void refresh();
            break;
        case "keyDown": {
            const cmd = action.split(".").at(-1);
            let request = { cmd };
            if (cmd === "cart") {
                const index = cartIndex(payload.settings);
                if (index === null) {
                    send("showAlert", context);
                    break;
                }
                request.index = index;
            } else if (transportCommands.has(cmd)) {
                const deck = targetDeck(payload.settings);
                if (deck === null) {
                    send("showAlert", context);
                    break;
                }
                // Older Broadcast versions reject "deck". They must never treat it as a main transport command.
                if (deck !== 0) request = { cmd: "deck", action: cmd, deck };
            }
            try {
                if (!(await callBroadcast(request)).ok) send("showAlert", context);
            } catch {
                send("showAlert", context);
            }
            void refresh();
            break;
        }
    }
});

const poll = setInterval(refresh, 750);
streamDeck.addEventListener("close", () => clearInterval(poll));
