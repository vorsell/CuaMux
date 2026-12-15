import { join, resolve } from "node:path";
// Build new objects so tokens and inherited CUA_* settings stay out of the SDK environment.
export function processOptions(
  address: string,
  logs: string,
  runtime: string,
  token: string,
  parent: NodeJS.ProcessEnv = process.env,
) {
  const dir = resolve(logs, "spacesd");
  const sdkEnv = {
    CUA_HOME: resolve(logs, "sdk"),
    CUA_TELEMETRY: "0",
    DO_NOT_TRACK: "1",
    NO_PROXY: "127.0.0.1,localhost",
    CUA_ENV_LOG_DIR: dir,
  };
  const inherited = Object.fromEntries(
    Object.entries(parent).filter(([name]) => !/^CUA_/i.test(name)),
  );
  return {
    dir,
    sdkEnv,
    env: {
      ...inherited,
      ...sdkEnv,
      CUA_ENV_DATA_DIR: join(runtime, "data"),
      CUA_ENV_TOKEN: token,
    },
    args: [
      "serve",
      "--listen",
      address,
      "--quic-port",
      "0",
      "--no-mcp",
      "--no-driver",
      "--no-access-log",
      "--cursor-probe",
      "false",
    ],
  };
}
