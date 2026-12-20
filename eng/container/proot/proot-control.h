/* MiniRP's control channel, included only by the patched PRoot event loop.
 * The trusted launcher supplies a private socketpair endpoint, and the
 * first guest child closes it before entering its executable. */
#include <fcntl.h>
#include <poll.h>
#include <sys/signalfd.h>
#include <sys/socket.h>
#include <sys/syscall.h>

static int minirp_control = -1;
static int minirp_events = -1;
static bool minirp_freezing;
static bool minirp_freeze_acknowledged;
static uint64_t minirp_epoch;
static uint64_t minirp_cancel_epoch;
static bool minirp_cancel_acknowledged;

static void minirp_ack(char command)
{
	if (send(minirp_control, &command, 1, MSG_NOSIGNAL) != 1)
		_exit(EXIT_FAILURE);
}

static void minirp_setup_control(void)
{
	const char *value = getenv("MINIRP_PROOT_CONTROL_FD");
	if (!value)
		return;
	if (strcmp(value, "3") || fcntl(3, F_SETFD, FD_CLOEXEC) < 0 ||
	    fcntl(3, F_SETFL, O_NONBLOCK) < 0)
		_exit(EXIT_FAILURE);
	minirp_control = 3;
	sigset_t mask;
	sigemptyset(&mask);
	sigaddset(&mask, SIGCHLD);
	if (sigprocmask(SIG_BLOCK, &mask, NULL) < 0)
		_exit(EXIT_FAILURE);
	minirp_events = signalfd(-1, &mask, SFD_CLOEXEC | SFD_NONBLOCK);
	if (minirp_events < 0)
		_exit(EXIT_FAILURE);
}

static bool minirp_is_own_stop(Tracee *tracee)
{
	siginfo_t info;
	return minirp_control >= 0 &&
		ptrace(PTRACE_GETSIGINFO, tracee->pid, NULL, &info) == 0 &&
		info.si_signo == SIGSTOP && (info.si_code == SI_TKILL || info.si_code == SI_USER) &&
		info.si_pid == getpid();
}

static bool minirp_worker_member(Tracee *tracee)
{
	if (tracee->vpid == 1 || tracee->minirp_worker_thread)
		return true;
	pid_t tgid, parent, tracer;
	if (read_proc_status_ids(tracee->pid, &tgid, &parent, &tracer) < 0)
		return false;
	for (Tracee *candidate = get_first_tracee(); candidate; candidate = LIST_NEXT(candidate, link)) {
		if (candidate->vpid == 1 && candidate->pid == tgid)
			return true;
	}
	return false;
}

static void minirp_stop_tree(void)
{
	for (Tracee *tracee = get_first_tracee(); tracee; tracee = LIST_NEXT(tracee, link)) {
		if (tracee->terminated || !tracee->running || tracee->minirp_stop_sent || tracee->pending_child)
			continue;
		pid_t tgid, parent, tracer;
		if (read_proc_status_ids(tracee->pid, &tgid, &parent, &tracer) < 0) {
			/* A dying tracee still needs its wait event before acknowledgement. */
			continue;
		}
		if (tracer != getpid())
			_exit(EXIT_FAILURE);
		if (syscall(__NR_tgkill, tgid, tracee->pid, SIGSTOP) < 0) {
			if (errno != ESRCH)
				_exit(EXIT_FAILURE);
		} else {
			tracee->minirp_stop_sent = true;
		}
	}
}

static void minirp_thaw_tree(void)
{
	minirp_freezing = false;
	minirp_freeze_acknowledged = false;
	for (Tracee *tracee = get_first_tracee(); tracee; tracee = LIST_NEXT(tracee, link)) {
		tracee->minirp_stop_sent = false;
		if (!tracee->minirp_held)
			continue;
		tracee->minirp_held = false;
		if (!tracee->terminated && !restart_tracee(tracee, tracee->minirp_resume_signal)) {
			pid_t tgid, parent, tracer;
			if (read_proc_status_ids(tracee->pid, &tgid, &parent, &tracer) == 0 && tracer == getpid())
				_exit(EXIT_FAILURE);
		}
	}
}

static void minirp_cancel_tree(void)
{
	for (Tracee *tracee = get_first_tracee(); tracee; tracee = LIST_NEXT(tracee, link)) {
		if (!tracee->terminated && !minirp_worker_member(tracee) &&
		    tracee->minirp_epoch == minirp_cancel_epoch) {
			pid_t tgid, parent, tracer;
			if (read_proc_status_ids(tracee->pid, &tgid, &parent, &tracer) < 0)
				continue;
			if (tracer != getpid())
				_exit(EXIT_FAILURE);
			if (kill(tracee->pid, SIGKILL) < 0 && errno != ESRCH)
				_exit(EXIT_FAILURE);
		}
	}
}

static void minirp_request(char command)
{
	Tracee *worker = NULL;
	for (Tracee *tracee = get_first_tracee(); tracee; tracee = LIST_NEXT(tracee, link)) {
		if (tracee->vpid == 1 && !tracee->terminated)
			worker = tracee;
	}
	if (!worker)
		_exit(EXIT_FAILURE);
	switch (command) {
	case 'F':
		if (!minirp_freezing) {
			minirp_freezing = true;
			minirp_freeze_acknowledged = false;
		} else if (minirp_freeze_acknowledged) {
			minirp_ack('F');
		}
		break;
	case 'R':
		if (!minirp_freeze_acknowledged)
			_exit(EXIT_FAILURE);
		minirp_thaw_tree();
		minirp_ack('R');
		break;
	case 'B':
		if (minirp_freezing || worker->minirp_epoch || ++minirp_epoch == 0)
			_exit(EXIT_FAILURE);
		worker->minirp_epoch = minirp_epoch;
		minirp_ack('B');
		break;
	case 'C':
		if (!worker->minirp_epoch || minirp_freezing)
			_exit(EXIT_FAILURE);
		minirp_cancel_epoch = worker->minirp_epoch;
		minirp_cancel_acknowledged = false;
		break;
	case 'E':
		worker->minirp_epoch = 0;
		minirp_cancel_epoch = 0;
		minirp_cancel_acknowledged = false;
		minirp_ack('E');
		break;
	default:
		_exit(EXIT_FAILURE);
	}
}

static void minirp_process_control(void)
{
	if (minirp_control < 0)
		return;
	char command;
	ssize_t size = recv(minirp_control, &command, 1, MSG_DONTWAIT);
	if (size == 1)
		minirp_request(command);
	else if (size == 0 || (size < 0 && errno != EAGAIN && errno != EINTR))
		_exit(EXIT_FAILURE);
	if (minirp_freezing)
		minirp_stop_tree();
	if (minirp_cancel_epoch && !minirp_cancel_acknowledged)
		minirp_cancel_tree();
}

/* Call only after draining all waitpid events, including auto-attached fork
 * and clone children. Merely sending a stop signal isn't a freeze receipt. */
static void minirp_idle(void)
{
	bool running = false, cancel_pending = false;
	for (Tracee *tracee = get_first_tracee(); tracee; tracee = LIST_NEXT(tracee, link)) {
		if (tracee->terminated)
			continue;
		/* Unresolved clone relationships must be accounted for before a
		 * stable snapshot or cancellation receipt can be published. */
		if (tracee->running || tracee->pending_child || !tracee->exe)
			running = true;
		if ((!minirp_worker_member(tracee) && tracee->minirp_epoch == minirp_cancel_epoch) || !tracee->exe || tracee->pending_child)
			cancel_pending = true;
	}
	if (minirp_freezing && !minirp_freeze_acknowledged && !running) {
		minirp_freeze_acknowledged = true;
		minirp_ack('F');
	}
	if (minirp_cancel_epoch && !minirp_cancel_acknowledged && !cancel_pending) {
		minirp_cancel_acknowledged = true;
		minirp_ack('C');
	}
	struct pollfd fds[] = {{.fd = minirp_control, .events = POLLIN}, {.fd = minirp_events, .events = POLLIN}};
	if (poll(fds, 2, shadow_pipes_held() ? 50 : -1) < 0 && errno != EINTR)
		_exit(EXIT_FAILURE);
	if (fds[1].revents & POLLIN) {
		struct signalfd_siginfo info;
		while (read(minirp_events, &info, sizeof(info)) == sizeof(info)) { }
	}
}
