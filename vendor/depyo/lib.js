// Game Dumper: depyo as one plain script. It relies on loose mode, so it can't be part of a module.
const { Buffer } = require('buffer/');
globalThis.global = globalThis; globalThis.Buffer = Buffer; globalThis.g_cliArgs = {};
globalThis.process = { argv: [], exit() {}, hrtime: Object.assign(() => [0, 0], { bigint: () => 0n }), env: {}, stdout: { write() {} }, stderr: { write() {} } };
globalThis.console = { log() {}, error() {}, warn() {}, info() {}, debug() {} };
globalThis.PycReader = require('./lib/PycReader').PycReader;
globalThis.PycDecompiler = require('./lib/PycDecompiler');
globalThis.PycDisassembler = require('./lib/PycDisassembler');
