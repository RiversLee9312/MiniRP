self.addEventListener("message", ({ data: client }) => connect(client), { once: true });

function connect(client) {
  const source = new EventSource("/api/events?" + new URLSearchParams({ surface: "1", client }));
  let restart = true;
  source.addEventListener("surface", ({ data }) => postMessage({ surface: data }));

  source.onopen = () => {
    restart = true;
  };

  source.onerror = () => postMessage({ connected: false });

  source.onmessage = ({ data }) => {
    const events = JSON.parse(data);
    postMessage({ events, restart, ...(restart && { connected: true }) });
    restart = false;
  };
}
