const source = new EventSource("/api/events");
let restart = true;

source.onopen = () => {
  restart = true;
};

source.onerror = () => postMessage({ connected: false });

source.onmessage = ({ data }) => {
  const events = JSON.parse(data);
  postMessage({ events, restart, ...(restart && { connected: true }) });
  restart = false;
};
