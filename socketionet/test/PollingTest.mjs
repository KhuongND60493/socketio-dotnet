import { io as Client } from "socket.io-client";

const BASE_URL = "http://127.0.0.1:5002";

async function delay(ms) {
  return new Promise(resolve => setTimeout(resolve, ms));
}

async function testPolling() {
  console.log("Testing polling transport...\n");
  
  const client = new Client(BASE_URL, {
    reconnection: false,
    transports: ["polling"],  // polling only
    reconnectionDelay: 100,
  });

  client.on("connect", () => {
    console.log(`✓ Connected (polling) - id: ${client.id}`);
    
    client.emit("echo", "hello-polling");
    
    client.once("echo-reply", (msg) => {
      console.log(`✓ Echo reply: ${msg}`);
      client.disconnect();
      process.exit(0);
    });
  });

  client.on("connect_error", (err) => {
    console.error(`✗ Connect error: ${err.message}`);
    process.exit(1);
  });

  client.on("error", (err) => {
    console.error(`✗ Error: ${err}`);
    process.exit(1);
  });

  setTimeout(() => {
    console.error("✗ Timeout");
    process.exit(1);
  }, 10000);
}

testPolling();
