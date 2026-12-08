import { io } from "socket.io-client";

// Connect to root namespace "/" on the server
// Do NOT include path in URL — use path option instead
const socket = io("http://127.0.0.1:5002", {
  path: "/socket.io",  // Engine.IO endpoint path, not Socket.IO namespace
  transports: ["websocket", "polling"],
  reconnection: false,
});

socket.on("connect", () => {
  console.log("✓ Connected:", socket.id);
  socket.emit("echo", "hello from node");
});

socket.on("echo-reply", (msg) => {
  console.log("← echo-reply:", JSON.stringify(msg));
  socket.disconnect();
  process.exit(0);
});

socket.on("connect_error", (err) => {
  console.error("✗ connect_error:", err.message);
  process.exit(1);
});

socket.on("disconnect", (reason) => {
  console.log("disconnected:", reason);
  process.exit(0);
});

setTimeout(() => {
  console.error("✗ timeout, connected =", socket.connected);
  process.exit(1);
}, 6000);
